# Recipes

Task-shaped answers. Each one is self-contained.

- [Role-based configurations](#role-based-configurations)
- [Filter by a value on a child collection](#filter-by-a-value-on-a-child-collection)
- [Filter and sort by a derived value](#filter-and-sort-by-a-derived-value)
- [Return aggregates alongside the page](#return-aggregates-alongside-the-page)
- [Expose the contract as metadata](#expose-the-contract-as-metadata)

Five answers outgrew a section and have a page of their own:

| Page | For |
|------|-----|
| [Pagination without ASP.NET Core](./without-aspnetcore/) | gRPC services, console tools, workers, batch walks |
| [Performance and indexing](./performance/) | what to index, what a page costs, where deep paging stops being cheap |
| [Testing your pagination](./testing/) | asserting a config with no database, and the SQLite limits behind the ones that need one |
| [Troubleshooting](./troubleshooting/) | symptom → cause, for the cases where the error message is not the problem |
| [From nestjs-paginate](./migration/) | what carries over from the contract this one borrowed, and what deliberately does not |

---

## Role-based configurations

`.When(...)` captures a boolean at **build** time, so per-user gating means choosing between pre-built configs
rather than rebuilding one per request. Two roles, two cached configs, one builder:

```csharp
public sealed class ArticlePaginateConfigProvider : IPaginateConfigProvider<Article> {

    private static PaginateConfig<Article> Build(bool isModerator) => PaginateConfig<Article>.Create(b => b
        .WithLimits(20, 100)
        .Sortable("title", a => a.Title)
        .Sortable("published", a => a.Published)
        .DefaultSortBy("published", PaginateSortDirection.Desc)
        .WithTieBreaker(a => a.Id)
        .Searchable("title", a => a.Title)
        .Filterable("published", a => a.Published,
            PaginateFilterOperator.LessThanOrEqual, PaginateFilterOperator.GreaterThanOrEqual
        )
        .Filterable("isHidden", a => a.IsHidden, PaginateFilterOperator.Eq)
            .When(isModerator).ShowBadge("Moderator", "language-moderator")
    );

    public readonly static PaginateConfig<Article> Public    = Build(isModerator: false);
    public readonly static PaginateConfig<Article> Moderator = Build(isModerator: true);

    // The provider feeds OpenAPI. Return the widest documented surface — .When keeps the gated
    // fields in the metadata on both configs, so either works; the public one is the honest default.
    public PaginateConfig<Article> GetConfig() => Public;

}
```

```csharp
[HttpGet]
[PaginatedQuery<ArticlePaginateConfigProvider>]
public Task<PaginatedResponse<ArticleDto>> List([FromQuery] PaginateQuery request, CancellationToken ct) {
    var config = this.User.IsInRole("moderator")
        ? ArticlePaginateConfigProvider.Moderator
        : ArticlePaginateConfigProvider.Public;

    return db.Articles.PaginateAsync<Article, ArticleDto>(request, config, this.Request, ct);
}
```

A caller without the role filtering on `isHidden` gets the same `400` as one naming a field that does not
exist, so the gated field cannot be probed by comparing error messages. Note that this gates the **query**, not
the **rows** — restrict the underlying `IQueryable` as usual if the rows themselves are privileged.

### Cache the variants, do not rebuild per request

The obvious alternative — calling `Create(...)` inside the action with the current user's flag — works, and is
the wrong shape. `Create` walks every selector expression tree and freezes several dictionaries; doing that on
every request puts a build step on a hot path to produce one of a handful of distinct results.

Two static fields cover two roles. If the gate is a set of independent flags rather than a role, key a
`ConcurrentDictionary` on the combination and build each config once:

```csharp
private static readonly ConcurrentDictionary<bool, PaginateConfig<Article>> ByModerator = new();

public static PaginateConfig<Article> For(bool isModerator) =>
    ByModerator.GetOrAdd(isModerator, Build);
```

A zone given to [`WholeDays`](/reference/configuration/#wholedays) belongs in the key as well when it depends on the user.

Key it on the **permissions**, never on the user. One config per distinct combination of gates is the whole
population, and it is almost always small — if it is not, the gating probably belongs in the `IQueryable`
rather than in the config.

## Filter by a value on a child collection

```csharp
.FilterableMany(
    "tag",
    a => a.Tags,
    t => t.Slug,
    PaginateFilterOperator.Eq,
    PaginateFilterOperator.In,
    PaginateFilterOperator.ILike
)
```

```http
GET /articles?filter.tag=$eq:dotnet
GET /articles?filter.tag=$in:dotnet,efcore      ← either tag
```

Translates to `WHERE EXISTS (SELECT 1 FROM tags … WHERE slug = @p)`. The operator applies to a single element,
so `$in` means *has an element matching any of these*.

Need *has **all** of these*? Repeat the parameter — criteria on one field default to `AND`:

```http
GET /articles?filter.tag=$eq:dotnet&filter.tag=$eq:efcore
```

That is two independent `EXISTS` clauses ANDed together, which is the set-containment semantics you want.

## Filter and sort by a derived value

A field is an expression, not a column. What the client sees as one value may be a condition, a count, or a value of
the newest child row, and the list is still filtered, sorted, and paged on the server:

```csharp
// A condition the client reads as a state.
.Filterable("state", a => a.IsHidden ? "hidden" : a.Published > DateTimeOffset.UtcNow ? "scheduled" : "live",
    PaginateFilterOperator.Eq, PaginateFilterOperator.In
)
// A number of children, and a value of the newest one. The cast makes an article without comments
// a NULL, and NullsLast keeps it at the end of the list.
.Sortable("comments", a => a.Comments.Count)
.Sortable("lastComment", a => a.Comments.Max(c => (DateTimeOffset?)c.CreatedAt)).NullsLast()
```

```http
GET /articles?filter.state=$in:scheduled,hidden&sortBy=lastComment:DESC
```

Write the same expression into the projection, so the row shows what it was filtered by. An index on a plain column
does not serve a derived value: over a large table give the database an index on the expression, or a generated column.
Without a [null order](/reference/configuration/#null-order) the database decides, and on PostgreSQL the articles without
comments would lead the list above.

A value that depends on the caller, such as "my own vote", is captured when the configuration is built. Such a
configuration has to be built per request: unlike a role, the user is not something to cache by.

## Return aggregates alongside the page

Aggregates belong in a selector, not in the automatic projection:

```csharp
public sealed record ArticleSummary(Guid Id, string Title, int CommentCount, IReadOnlyList<string> Tags);

var page = await db.Articles.PaginateSelectAsync(request, config, a => new ArticleSummary(
    a.Id,
    a.Title,
    a.Comments.Count,
    a.Tags.Select(t => t.Slug).ToList()
), this.Request, ct);
```

One query; the `SELECT` mentions only these columns. If an aggregate needs CLR logic EF cannot translate —
rounding, a divide-by-zero guard — project the raw ingredients and finish them with
[`PaginateSelectMapAsync`](/guide/projections/#paginateselectmapasync-—-sql-then-finish-in-memory).

## Facet counts over the whole match set

The section above puts an aggregate on each row. A facet is the other kind: one number per bucket, computed
over **everything the request matched**, not over the page. `ApplyPaginateFilters` gives you that set as an
`IQueryable`, so the buckets come from the same filters as the page and cannot fall out of step with them:

```csharp
var matching = db.Articles.ApplyPaginateFilters(request, config).Query;

var page   = await db.Articles.PaginateAsync<Article, ArticleDto>(request, config, this.Request, ct);
var facets = await matching
    .GroupBy(a => a.Status)
    .Select(g => new { Status = g.Key, Count = g.Count() })
    .ToDictionaryAsync(r => r.Status, r => r.Count, ct);

return new { page.Items, page.Meta, page.Links, facets };
```

Needing **only a number**, for a badge or a tab, takes no page at all: `await matching.CountAsync(ct)` replaces a
list request with `limit=1` that is read for its `totalItems`. And a facet over a field the request also filters
counts only the chosen value; drop that field's own filter from the request first if the other buckets should keep
their numbers.

Two queries, deliberately — the counts are a separate question from the page. Anything else over the match
set works the same way (`SumAsync`, `MaxAsync`, an export that streams every row). See
[Query composers](/reference/composers/) for what the composer validates and what it leaves alone.

## Expose the contract as metadata

Every config can describe itself, which is handy for a self-documenting endpoint or an admin UI that builds
filter controls:

```csharp
[HttpGet("meta")]
public object Meta() {

    IPaginateConfig config = ArticlePaginateConfigProvider.Public;

    return new {
        defaultLimit = config.DefaultLimit,
        maxLimit     = config.MaxLimit,
        sortable     = config.SortableFields.Select(f => f.Name),
        searchable   = config.SearchableFields.Select(f => f.Name),
        filterable   = config.FilterableFields.Select(f => new {
            name      = f.Name,
            type      = f.Type.Name,
            operators = f.Operators.Select(Token),
        }),
    };

}

// What a client sends. The enum's own name, "GreaterThanOrEqual", is not a token of the query string.
private static string Token(PaginateFilterOperator op) => op switch {
    PaginateFilterOperator.Eq                 => "$eq",
    PaginateFilterOperator.In                 => "$in",
    PaginateFilterOperator.Null               => "$null",
    PaginateFilterOperator.StartsWith         => "$sw",
    PaginateFilterOperator.Contains           => "$contains",
    PaginateFilterOperator.ILike              => "$ilike",
    PaginateFilterOperator.GreaterThan        => "$gt",
    PaginateFilterOperator.GreaterThanOrEqual => "$gte",
    PaginateFilterOperator.LessThan           => "$lt",
    PaginateFilterOperator.LessThanOrEqual    => "$lte",
    PaginateFilterOperator.Between            => "$btw",
    _ => throw new ArgumentOutOfRangeException(nameof(op), op, null),
};
```

The same metadata is what the [OpenAPI transformer](/integrations/aspnetcore/#openapi) reads, so the two cannot disagree.
