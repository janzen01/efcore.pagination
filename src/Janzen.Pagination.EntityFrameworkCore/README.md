# Janzen.Pagination.EntityFrameworkCore

Provider-agnostic, configuration-driven **pagination, filtering and sorting** engine built for
Entity Framework Core.

The core of [Janzen.Pagination](https://github.com/janzen01/efcore.pagination): a fluent
per-entity configuration, an opinionated query-string contract, strict validation, and a
ready-made paginated response. Usable on its own; pair it with
[`Janzen.Pagination.PostgreSql`](https://www.nuget.org/packages/Janzen.Pagination.PostgreSql)
for native `ILIKE` search and
[`Janzen.Pagination.AspNetCore`](https://www.nuget.org/packages/Janzen.Pagination.AspNetCore)
for web pipeline integration.

The query-string contract is borrowed from [nestjs-paginate](https://github.com/ppetzold/nestjs-paginate)
(MIT) — the same parameters, operator names and response envelope.

## Install

```bash
dotnet add package Janzen.Pagination.EntityFrameworkCore
```

This is the `11.x` line, targeting .NET 11 and EF Core 11. The `10.x` line, for .NET 10, is serviced in
parallel; its documentation is [its own copy](https://janzen01.github.io/efcore.pagination/v10.1.x/).

## Quick start

```csharp
// 1. Describe what is sortable / searchable / filterable for an entity.
public sealed class ProductConfigProvider : IPaginateConfigProvider<Product>
{
    public PaginateConfig<Product> GetConfig() =>
        PaginateConfig<Product>.Create(b => b
            .WithLimits(defaultLimit: 25, maxLimit: 100)
            .Sortable("name", p => p.Name).ShowBadge("Public", "language-public") // optional badge shown in the API reference UI
            .DefaultSortBy("name")
            .WithTieBreaker(p => p.Id) // unique key appended as the final ordering → deterministic paging
            .Searchable("name", p => p.Name)
            .Filterable("status", p => p.Status, PaginateFilterOperator.Eq)
        );
}

// 2. Build a request (bound from the query string in ASP.NET, or directly for non-web callers)…
var request = new PaginateQuery { Page = 1, Limit = 25, SortBy = ["name:DESC"] };

// 3. …and execute against an IQueryable, projecting to a DTO.
PaginatedResponse<ProductDto> response = await dbContext.Products
    .PaginateAsync<Product, ProductDto>(request, config);
```

## Navigating pages

`response.Links` holds `first`/`previous`/`next`/`last` as URLs, but only when a `PaginateLinkContext` (path +
query parameters) was supplied — the ASP.NET Core package builds one from `HttpRequest`. Without a context
`Links` is `null`, because a URL is meaningless with no request to be relative to. Inside it, an absent link
(`previous` on the first page, `next` on the last) is `null` and stays in the payload as `null`.

`Meta` carries the counters plus `hasPreviousPage` / `hasNextPage` and an echo of the **effective** request —
`sortBy`, `search`, `searchBy`, `filter` after the config's defaults have been applied; `searchBy` stays empty
under `IgnoreSearchByInQueryParam()`. That is what a grid
header needs: a request that sent no `sortBy` still gets `"sortBy": ["name:ASC"]` back, because only the
server knows where `DefaultSortBy` landed. See
[Response contract](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/response/).

Off the web, navigate by `Meta` and `WithPage` instead; the result goes straight back into the engine:

```csharp
var next = response.Meta.HasNextPage
    ? request.WithPage(response.Meta.CurrentPage + 1)
    : null; // last page

// WithPage carries limit, sort, search, and filters over — only the page changes.
```

## Declaring fields

| Builder call | Enables | Notes |
|--------------|---------|-------|
| `.WithLimits(default, max)` | `page`, `limit` | **Required** — there is no implicit page size, unless shared defaults supply one. |
| `.Sortable(name, expr)` | `sortBy=name:ASC\|DESC` | Any expression the provider can put in `ORDER BY`. |
| `.DefaultSortBy(name, dir)` | — | Used when the request sends no `sortBy`; the field must be sortable. |
| `.NullsFirst()` / `.NullsLast()` | — | Where a sort by the preceding sortable field puts rows without a value, in either direction. |
| `.WithDefaultNullOrder(order)` | — | The same for every sortable field that can be null. Unset, the database decides, and PostgreSQL does the opposite of SQL Server and SQLite. |
| `.WithTieBreaker(expr)` | — | **Required** — unique key appended as the final ordering key on every query, so offset paging is deterministic. |
| `.Searchable(name, expr)` | `search`, `searchBy=name` | Selector must return `string?`. |
| `.SearchableValue(name, expr)` | `search`, `searchBy=name` | A number, date, enum, or id found by its whole value; an index on the column serves it. |
| `.SearchableWhere(name, condition)` | `search`, `searchBy=name` | A condition of your own over the row and the term, e.g., a text in a child row. |
| `.WithSearchMode(mode, maxWords?)` | — | `AllWords` splits the term, and each word has to be found in some searched field. Unset, the term is one piece of text. |
| `.Filterable(name, expr, ops…)` | `filter.name=$op:value` | At least one operator; the list is that field's allowlist. |
| `.Filterable(name, expr)` | `filter.name=$op:value` | Every operator the engine can build for `TValue` — see *Operator defaults* below. |
| `.FilterableMany(name, coll, expr, ops…)` | `filter.name=$op:value` | Matches any element of a child collection (`Any(...)`). |
| `.FilterableMany(name, coll, expr)` | `filter.name=$op:value` | The same derivation, from the value selector's type. |
| `.FilterableWhere<TValue>(name, condition)` | `filter.name=$eq:value` | A condition of your own over the row and the value, e.g., one filter over two columns. |
| `.WholeDays(zone?)` | `filter.name=$btw:2026-08-01,2026-08-31` | On the preceding filterable field, a date without a time stands for its whole day in `zone` (UTC when omitted). |
| `.WithGuards(…)` | — | Ceilings on filter values / conditions / sort fields / search length — the last bounds `$ilike` / `$sw` / `$contains` patterns too. |
| `.WithContainsLimit(mode)` | — | How `$contains` on a collection counts against the filter-value ceiling: over the whole request (default), per criterion, or not at all. |
| `.WithMinSearchLength(n)` | — | Rejects a `search` term shorter than `n`, measured after trimming, and a shorter `$ilike` / `$sw` / `$contains` pattern, measured as sent. |
| `.WithMaxOffset(n)` | — | Rejects a request that would skip more than `n` rows, before the count runs. |
| `.AllowUnlimited(maxRows)` | `limit=-1` | Opts into one-page-everything, with a mandatory row ceiling. |
| `.ShowBadge(name, cssClass?)` | — | Labels the preceding field in the OpenAPI output. |
| `.Describe(text)` | — | Says what the preceding field means, in its metadata and in the OpenAPI output. |
| `.When(bool)` | — | Gates the preceding field at query time; must be paired with `.ShowBadge`. |

```csharp
// Filter articles by any of their tags: ?filter.tag=$in:dotnet,efcore
.FilterableMany(
    "tag",
    a => a.Tags,
    t => t.Slug,
    PaginateFilterOperator.Eq,
    PaginateFilterOperator.In
)

// One filter over two columns: ?filter.person=$eq:nov
// Matches compares the way `search` does; x.LastName.Contains(value) would ignore UsePostgreSql() and the length guards.
.FilterableWhere<string>("person", (x, value) =>
    PaginateFunctions.Matches(x.FirstName, value) || PaginateFunctions.Matches(x.LastName, value)
)

// Tighter guards than the defaults (100 / 20 / 5 / 256)
.WithGuards(maxFilterValues: 25, maxSortFields: 3)   // an omitted guard is left unset, not reset
```

## Checking a configuration

A field the database cannot translate builds fine and fails on the first request that uses it. `FindProblems` tries every
field with every operator, without running a query or opening a connection, so one test covers them all:

```csharp
Assert.Empty(config.FindProblems(db.Products));
```

It also reports a tie-breaker that is not unique, a filter whose type nothing can read, a range over an enum stored as text,
and a name declared twice. See
[Configuration API](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/configuration/#findproblems).

## Shared limits and guards

Every limit and guard, the search mode, and the null order can come from a shared object instead of being retyped per resource —
explicitly per config, or once at startup:

```csharp
var defaults = new PaginateConfigDefaults { DefaultLimit = 25, MaxLimit = 100 };

PaginateConfig<Product>.Create(defaults, b => …);   // explicit
PaginateConfigDefaults.Shared = defaults;           // ambient, read at Build() time
```

A `WithLimits` / `WithGuards` / `WithX` call beats the object passed to `Create`, which beats `.Shared`, which
beats the engine’s own constant — so a shared value is never a ceiling a config cannot raise. `AllowUnlimited`
is deliberately not shareable: an unbounded read is a claim about one resource’s size.
[Full reference](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/configuration/#shared-defaults)

## Operator defaults

Omitting the operator list grants every operator the engine can build for that type: the pattern operators
for `string`, the range operators for numbers and dates, `Eq`/`In` for `Guid`, `char`, and enums, and `Null`
wherever the value can actually be null. A type with no derivation throws at configuration time rather than
guessing.

```csharp
.Filterable("age",  p => p.Age)                                    // Eq, In, Gt, Gte, Lt, Lte, Between
.Filterable("name", p => p.Name)                                   // Eq, In, Null, StartsWith, Contains, ILike
.Filterable("price", p => p.Price, PaginateFilterOperators.For<decimal>())   // the same set, spelled out
```

A field declared this way widens when the library adds an operator to one of those rows, which is called out
in that release's notes. On a large table, prefer listing what you actually serve.

A selector may cross a navigation — `p => p.Author!.Name`, conventionally named `author.name` — and on a
plain `IQueryable` a row whose intermediate is `null` behaves as the database would: no match, and `$null`
matches. [Full reference](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/configuration/#nested-attributes)

## Badges

Attach an optional presentation **badge** (a label and optional CSS class) to any sortable, searchable, or filterable
field with `.ShowBadge(name, cssClass?)` immediately after declaring it. Badges surface in the generated OpenAPI
metadata and render as chips in the API reference UI (e.g., Scalar):

```csharp
.Sortable("slug", p => p.Slug).ShowBadge("Public", "language-public")
.Searchable("title", p => p.Title).ShowBadge("Beta")                    // no class → neutral chip
.Filterable("id", p => p.Id, PaginateFilterOperator.Eq).ShowBadge("Stable", "language-stable")
```

`ShowBadge` targets the field declared immediately before it. The library imposes no palette and does not validate
the class — you color the chip via your API reference's **custom CSS**, and which classes survive is that UI's rule.
With Scalar, use a `language-` prefix: its markdown sanitizer keeps no other class on inline code. Then register e.g.,
`.language-public { background:#277A2C; color:#fff; border-radius:4px; padding:1px 6px }`.

## Conditional fields (RBAC)

Mark a field with `.When(bool)` to make it **conditional**: it stays in the OpenAPI docs (the widest surface) but at
query time is treated as not configured whenever the condition is `false` — a request targeting it gets a `400`, worded
exactly like an unknown field so the field's existence isn't disclosed. `.When` **must** be paired with `.ShowBadge(...)`
so the restriction is documented, otherwise `Build()` throws:

```csharp
PaginateConfig<Article>.Create(b => b
    .WithLimits(25, 100)
    .WithTieBreaker(a => a.Id)
    .Sortable("title", a => a.Title)
    .Filterable("isDeleted", a => a.IsDeleted, PaginateFilterOperator.Eq)
        .When(currentUser.IsAdmin).ShowBadge("Admin only", "language-admin")
);
```

`.When` takes a plain boolean — you evaluate it from your own context (role, claims, tenant, feature flag); the library
stays auth-agnostic. The condition is captured when the config is **built**, so per-user gating means one cached config
**per distinct set of permissions** — two roles, two static fields — rather than calling `Create` per request. Building
walks every selector expression tree, which is not work that belongs on a hot path.

## Projection strategies

Four ways to shape each page row into a DTO — pick the cheapest that fits:

| Strategy     | Entry point                                        | Runs where     | Use for |
|--------------|----------------------------------------------------|----------------|---------|
| **Auto**     | `PaginateAsync<TEntity, TResult>(request, config)`           | SQL            | DTOs buildable by convention: scalars (`DateOnly`, `TimeOnly`, and `TimeSpan` included), single nested objects, and the NodaTime → BCL conversions such as `Instant → DateTimeOffset`. |
| **Selector** | `PaginateSelectAsync<TEntity, TResult>(request, config, selector)` | SQL (+ shaper) | Anything expressible as a `Select`: aggregates, **sub-collections**, conversions — in one narrow query. |
| **Selector + finalize** | `PaginateSelectMapAsync<TEntity, TProjection, TResult>(request, config, selector, postMap)` | SQL + in-memory | Most of the row translates, but a field or two needs a CLR computation EF can't translate (weighted aggregate over a sub-collection with a guard/rounding). Narrow `SELECT`; `postMap` finalizes the page only (O(page size)). |
| **Map**      | `PaginateMapAsync<TEntity, TResult>(request, config, map)`   | in memory      | Only when the response needs the **fully loaded entity**. Over-fetches by design. |

Each strategy has its own name rather than being an overload of `PaginateAsync`, so the call site says which one it
uses: `Select` means projected in SQL, `Map` means mapped in memory.

`TEntity` comes first in every entry point: these are C# extension-block members, so explicit type arguments
must name the entity type before the result type. Where a `selector`, `postMap`, or `map` lambda is passed,
all type arguments are inferable — `db.Products.PaginateSelectAsync(request, config, selector)` also compiles.

### Sub-collections + NodaTime conversions in a single query

A DTO that has **both** one-to-many sub-collections **and** `Instant → DateTimeOffset` conversions
(even *inside* the sub-collection items) does **not** need `PaginateMapAsync`. Because the selector is the
query's terminal projection, EF Core runs the column reads and sub-collection materialization in SQL and
applies the (free) `Instant → DateTimeOffset` reinterpret in the shaper, over the page rows only:

```csharp
PaginatedResponse<ProductSummary> page = await db.Products.PaginateSelectAsync<Product, ProductSummary>(request, config,
    p => new ProductSummary(
        p.Id,
        p.Name,
        p.ReleasedAt.ToDateTimeOffset(),                                     // Instant  → DateTimeOffset
        p.DiscontinuedAt.HasValue ? p.DiscontinuedAt.Value.ToDateTimeOffset() // Instant? → DateTimeOffset?
                                  : (DateTimeOffset?)null,
        p.Reviews.Select(r => new ReviewDto(
            r.Id,
            r.Reviewer,
            r.PostedAt.ToDateTimeOffset()                      // conversion INSIDE a sub-collection
        )).ToList()
    )
);
```

This executes as a **single** query whose `SELECT` lists only the referenced columns — an unused `jsonb`
column is never fetched. The `Instant → DateTimeOffset` casts come from
[`Janzen.Pagination.NodaTime`](https://www.nuget.org/packages/Janzen.Pagination.NodaTime).

## Query-string contract

| Parameter        | Repeatable | Example                              | Meaning |
|------------------|:----------:|--------------------------------------|---------|
| `page`           | no         | `?page=2`                            | 1-based page number; defaults to 1. |
| `limit`          | no         | `?limit=50`                          | Page size; defaults to `DefaultLimit`, rejected above `MaxLimit`. |
| `sortBy`         | yes        | `?sortBy=price:DESC&sortBy=name:ASC` | Applied in the order given. |
| `search`         | no         | `?search=smith`                      | Free text over the searchable fields. |
| `searchBy`       | yes        | `?searchBy=name`                     | Narrows `search` to a subset of them. |
| `filter.<field>` | yes        | `?filter.status=$eq:Active`          | One or more criteria per field. |

Anything else in the query string is ignored, so clients keep their own tracking parameters. `page` and
`limit` are validated and return `400`.

### Filter operators

```
filter.<field> = [$not:] [$and: | $or:] $<operator>[:<value>[,<value>…]]
```

| Token | Applies to | Meaning |
|-------|------------|---------|
| `$eq` | any | `= value` |
| `$in` | any | `IN (a, b, c)` — comma-separated |
| `$null` | any | `IS NULL` |
| `$sw` | string | `LIKE 'value%'` |
| `$ilike` | string | `LIKE '%value%'` — native `ILIKE` with the PostgreSql package |
| `$contains` | string or collection | on a string: same as `$ilike`; on a collection: contains **all** listed values |
| `$lt` `$lte` `$gt` `$gte` | comparable | `<` `<=` `>` `>=` |
| `$btw` | comparable | inclusive range — exactly two comma-separated values |

Each field whitelists its own
[operators](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/query-string/#operator-reference); one that is not
granted for that field is a `400`.

```http
?filter.status=$in:Active,Draft
?filter.price=$btw:10,99.90
?filter.deletedAt=$not:$null
?filter.price=$gte:100&filter.price=$lte:500       # criteria on one field default to AND
?filter.status=$eq:Active&filter.status=$or:$eq:Draft
```

Criteria on different fields are always ANDed; there is no cross-field `OR` or grouping. `$and` / `$or` say how a
criterion joins the **one before it**, so a field's first criterion cannot carry one — `filter.status=$or:$eq:Draft`
is a `400`. Enums are addressed **by name** (`Active`, or the name `[JsonStringEnumMemberName]` gives it), numbers
and dates use the invariant culture, and values are emitted as SQL parameters rather than inlined literals.

Any type implementing **`IParsable<TSelf>`** is filterable with no registration at all, so a strongly-typed id
of your own works as a filter value as it stands. Register a parser only to accept a different format from the
one its `TryParse` does.

The full contract is the [Query-string
contract](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/query-string/); what each type accepts is
[value formats](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/query-string/#value-formats), and every `400`
a filter can produce is [Errors](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/errors/#filter-operators).

## Composing without executing

Two extension methods build the query the engine would run and hand it back unexecuted — for a `ToQueryString()`
you can assert on, and for anything computed over the **matching set** rather than the page:

```csharp
// The page query: filters, search, ordering (tie-breaker included), Skip/Take. No count, no projection.
var composed = db.Products.ApplyPagination(request, config);
string sql   = composed.Query.ToQueryString();   // the engine's query, minus the projection it would add
// composed also carries the effective Page/Limit/SortBy/Search/SearchBy/Filter, for a custom envelope.

// The matching set: filters and search only. Facets, sums, exports.
var facets = await db.Products.ApplyPaginateFilters(request, config).Query
    .GroupBy(p => p.Status)
    .Select(g => new { Status = g.Key, Count = g.Count() })
    .ToListAsync(ct);
```

Both return the same `PaginateComposedQuery<TEntity>` and reject exactly what `PaginateAsync` rejects, at
compose time. That includes `sortBy` on `ApplyPaginateFilters`, which reports the ordering that would apply
without applying it. See
[Query composers](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/composers/).

## Documentation

- [Getting started](https://janzen01.github.io/efcore.pagination/v11.0.x/guide/getting-started/)
- [Configuration](https://janzen01.github.io/efcore.pagination/v11.0.x/guide/configuration/)
- [Projections](https://janzen01.github.io/efcore.pagination/v11.0.x/guide/projections/)
- [Query-string contract](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/query-string/)
- [Response contract](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/response/)
- [Configuration API](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/configuration/)
- [Query composers](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/composers/)
- [Errors](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/errors/)
- [Cookbook](https://janzen01.github.io/efcore.pagination/v11.0.x/recipes/)

## Trimming & Native AOT

The engine builds LINQ expression trees and uses reflection (DTO projection mapping, `MakeGenericMethod`),
so it is **not compatible with trimming or Native AOT**. Every public entry point that reaches that
reflection is annotated with `[RequiresUnreferencedCode]` / `[RequiresDynamicCode]` — the four
`Paginate*Async` methods, the two composers, `PaginateFilterOperators.For`, and the `Filterable` /
`FilterableMany` builder overloads, which construct the engine's filter fields and, in the
operator-less form, derive the operator set from the field's type. Consumers
building trimmed or AOT applications therefore get accurate analyzer warnings rather than silent
runtime failures, and the analyzers run on this repository's own build so the set cannot quietly fall
behind the code.

## Debugging

The package ships **embedded PDBs with Source Link**, so a debugger steps straight into these sources at the exact
commit the version was built from. Nothing to configure: no symbol server, no separate symbol download, and it works
offline.

## License

[MIT](https://github.com/janzen01/efcore.pagination/blob/master/LICENSE) © Lubos Jansky
