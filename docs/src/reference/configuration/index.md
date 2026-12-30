# Configuration API

Every method on `PaginateConfigBuilder<TEntity>`: what it declares, and what it refuses. For the ideas behind
these declarations — why the surface is an allowlist, what you have to decide before writing one — read
[Guide → Configuration](/guide/configuration/) first. This page is for looking one method up.

Two kinds of rejection appear below, and the difference matters because they surface at different times:

| | Thrown by | Reaches |
|---|---|---|
| **Configuration-time** | the builder method, or `Create` at the end | your startup, as `ArgumentException` / `InvalidOperationException` |
| **Request-time** | the engine, per request | the caller, as `400` — see [Errors](../errors/) |

A configuration error is a bug in your code and fails loudly at build; a request error is a caller's mistake
and is part of the published contract.

## `Create` and what it defers

```csharp
PaginateConfig<Product> config = PaginateConfig<Product>.Create(builder => builder
    .WithLimits(25, 100)
    .Sortable("name", p => p.Name)
    .WithTieBreaker(p => p.Id)
);
```

`Create` runs your lambda and then builds. Field names are **arbitrary public aliases** — they need not match
property names, they are matched case-insensitively, and declaring the same name twice for the same kind
replaces the earlier declaration silently rather than throwing.

Building walks expression trees and freezes several dictionaries, so build **once**: a static field, or a
singleton in DI. The result is immutable and safe to share across threads.

These checks cannot run when their own builder method is called, because they depend on declarations that may
come later or on values that may arrive from a defaults object. They run at the end of `Create`, in this
order, and each throws `InvalidOperationException`:

| Check | Message |
|---|---|
| `WithLimits` was never called, and no defaults object supplied both halves | `Pagination limits must be configured explicitly via WithLimits(defaultLimit, maxLimit).` |
| a resolved guard is zero or negative | `<Guard> must be greater than zero.` |
| `defaultLimit` above `maxLimit` after resolution | `Default limit 50 must not be greater than max limit 25.` |
| a resolved `MaxOffset` below zero | `MaxOffset must not be negative.` |
| `MinSearchLength` above `MaxSearchLength` | `Min search length 10 must not be greater than max search length 5.` |
| a `DefaultSortBy` field is not also `Sortable` | `Default sort field 'x' is not sortable.` |
| [`WithTieBreaker`](#withtiebreaker) was never called | `A pagination configuration requires WithTieBreaker(...): …` |
| a `.When(...)` field has no `.ShowBadge(...)` | `A field configured with .When(...) must also declare .ShowBadge(...) so the condition is documented in the OpenAPI output.` |
| an explicit operator list names one the field's type cannot carry | `Filter 'x' allows operator '$gt', which the engine cannot build for type 'Boolean'. …` |

The tie-breaker row is the one most likely to surprise an upgrade: it is required outright rather than "a
default sort **or** a tie-breaker", and a configuration that omits it no longer builds — see
[`WithTieBreaker`](#withtiebreaker) for why the weaker rule does not hold.

So a config that compiles can still throw on first use. Build it in a startup path, or in a test, rather than
lazily on the first request.

None of these checks knows the database. A field it cannot translate builds without a word;
[`FindProblems`](#findproblems) is what finds it.

---

## Limits

### `WithLimits`

```csharp
.WithLimits(defaultLimit: 25, maxLimit: 100)
```

**Required, like [`WithTieBreaker`](#withtiebreaker)**, unless [shared defaults](#shared-defaults) supply both
values. `defaultLimit` is the page size when the request sends no `limit`; `maxLimit` is the largest a caller
may ask for. There is no implicit default, because the right page size is a property of
the resource — how wide the row is, how expensive the projection — not of the library.

An over-limit request is **rejected, never clamped**: `?limit=5000` against `maxLimit: 100` returns
`400 Query parameter 'limit' must be between 1 and 100.` rather than quietly serving 100. A caller that
asked for 5000 and received 100 would page through the collection wrongly and never find out.

**Rejects at configuration time:**

- `defaultLimit <= 0` → `ArgumentOutOfRangeException`, `Default limit must be greater than zero.`
- `maxLimit <= 0` → `ArgumentOutOfRangeException`, `Max limit must be greater than zero.`
- `defaultLimit > maxLimit` → `ArgumentException`, `Default limit must not be greater than max limit.` — and again at `Build()` as an `InvalidOperationException` naming both numbers, for the case where the two halves arrive from different places (see [Shared defaults](#shared-defaults))

---

## Guards

Ceilings that bound what a single request may cost. They are not authorization — they are the answer to
"one caller sent `?filter.tag=$in:` with nine thousand values".

### `WithGuards`

```csharp
.WithGuards(maxFilterValues: 100, maxFilterConditions: 20, maxSortFields: 5, maxSearchLength: 256)
```

Optional; the values above are the engine’s own defaults. Each parameter is independent, so name only the
ones you are changing — an omitted one is **not set here at all**, so it still falls through to the shared
defaults below:

```csharp
.WithGuards(maxFilterValues: 500)     // large $in lists on this resource, everything else default
```

::: warning `$contains` on a collection is one condition per value
Every different value listed for `$contains` on a collection field is an `AND`-ed condition of its own. SQLite accepts
1 000 levels in one statement and counts one for each of them, added up over the criteria that are `AND`-ed; criteria
joined with `$or:` do not add up. Past that the request is a `500`:
`SQLite Error 1: 'Expression tree is too large (maximum depth 1000)'`. The default limit of 100 values
[in the whole request](#withcontainslimit) stays far below it. Where SQLite serves such a field, keep a raised
`maxFilterValues` below 1 000 too, with some room for the other conditions of the statement. A long list of days on a
[whole-day field](#wholedays) meets the same limit.

Up to `11.0.0` the same list was also that deep in the expression tree, because the conditions were folded into a
left-leaning `AND` chain, and a long one could overflow the stack. Measured on those versions, one value count per
process:

| `maxFilterValues` | SQLite | LINQ-to-Objects |
|---:|---|---|
| 100 (default) … 900 | fine | fine |
| 1 000 | `SQLite Error 1: 'Expression tree is too large (maximum depth 1000)'`, surfacing as a `500` | fine |
| 10 000 | — | **`StackOverflowException` while compiling the expression, which kills the process** |

The second one cannot be caught: .NET terminates on a stack overflow by design, so no handler, middleware or
`try` block sees it. On those versions, keep this guard within a few hundred.
:::

What each one actually counts is where the surprises live:

| Guard | Default | Counted over | Exceeded → |
|-------|--------:|--------------|------------|
| `MaxFilterValues` | 100 | **one comma-separated list, per criterion.** `$in`, `$btw` and `$contains`-on-a-collection are the operators that take lists. Two `$in` criteria of 80 values each pass. `$contains` on a collection is also added up [over the whole request](#withcontainslimit), and so are the days of `$in` on a [whole-day field](#wholedays). | `400 Filter 'x' accepts at most N values.` |
| `MaxFilterConditions` | 20 | **every `filter.*` value across every field**, added together — 20 in total, not 20 per field. | `400 Too many filter conditions; at most N are allowed.` |
| `MaxSortFields` | 5 | **only `sortBy` values sent by the request.** `DefaultSortBy` entries and the tie-breaker are appended afterward and are never measured against it. | `400 Too many sort fields; at most N are allowed.` |
| `MaxSearchLength` | 256 | characters of `search`, **and** of a `$ilike` / `$sw` / `$contains` pattern on a string field — the two emit the same `LIKE`. Checked before the query is built. | `400 Search term must not exceed N characters.` / `400 Filter 'x' pattern must not exceed N characters.` |

`MaxLimit` belongs to the same family but is set by [`WithLimits`](#withlimits), not here.

**Rejects at configuration time:** each of the four values must be greater than zero, otherwise
`ArgumentOutOfRangeException` with `Max filter values must be greater than zero.`,
`Max filter conditions must be greater than zero.`, `Max sort fields must be greater than zero.` or
`Max search length must be greater than zero.` respectively.

---


### `WithContainsLimit` <Badge type="tip" text="11.0.1" />

```csharp
.WithContainsLimit(PaginateContainsLimit.PerCriterion)
```

Says how the values of `$contains` on a **collection** field are counted against `maxFilterValues`. Each of them is a
condition of its own in the query, so a list split over several criteria costs the database as much as one long list.

| Value | What is counted | Exceeded → |
|-------|-----------------|------------|
| `PerRequest` (default) | the values of every such criterion on every collection field of the request, added up | `400 Too many '$contains' values; at most N are allowed in one request.` |
| `PerCriterion` | each criterion alone, the way `$in` is; up to `11.0.0` this was the only way | `400 Filter 'x' accepts at most N values.` |
| `None` | nothing, so the size of the request is the only bound | — |

When 100 values are too few, raise `maxFilterValues` before changing this. `None` leaves the number of conditions to
the caller, and the database then refuses or struggles with a statement that has too many of them; see the warning
above. `$in`, `$btw`, and `$contains` on a string field are not affected by any of the three.

It can be shared as `PaginateConfigDefaults.ContainsLimit`, and a configuration can set any of the three over a shared
one.

### `WithMinSearchLength` <Badge type="tip" text="10.1.0" />

```csharp
.WithMinSearchLength(3)
```

The other end of `MaxSearchLength`, and the more useful one on a large table: `?search=a` across three
unindexed text columns is the cheapest way a caller can make the database read every row. Defaults to 1 —
any non-blank term runs.

The term is measured **after trimming**, and trimming happens before the search is built either way, so
`?search=%20%20a%20%20` is a three-character term that searches for `a` — not a five-character one that
searches for the spaces.

It bounds the three pattern operators too. `$ilike`, `$sw` and `$contains`-on-a-string emit the identical
`LIKE '%…%'`, and the derived operator set puts all three within reach of the `Filterable("name", x => x.Name)`
shorthand, so guarding only `search` would leave the same scan reachable through any field whitelisted for them
— down to `?filter.name=$ilike:`, a zero-length value that matched every non-`NULL` row. A filter value is never
trimmed, so a pattern is measured **as sent**, and the rejection reads
`400 Filter 'x' pattern must be at least N characters.`

Where the search is [read word by word](#withsearchmode), the longest word is measured, and a shorter one next to it runs.

**Rejects at configuration time:** a value below 1 → `ArgumentOutOfRangeException`; a value above
`MaxSearchLength` → `InvalidOperationException` at `Build()`, naming both numbers.

### `WithMaxOffset` <Badge type="tip" text="10.1.0" />

```csharp
.WithMaxOffset(50_000)
```

Caps how many rows a request may skip — `(page - 1) × limit`. Unset by default. The check is arithmetic, so
it runs **before the count query**: a guarded deep page is refused without the database being asked anything
at all.

It is a ceiling on the offset rather than on the page number on purpose. The offset is what the database
pays for, and which page a given offset corresponds to moves with `limit` — at `maxOffset: 100`, page 11 is
reachable at `limit=10` and page 4 is not at `limit=50`.

### `AllowUnlimited` <Badge type="tip" text="10.1.0" />

```csharp
.AllowUnlimited(maxRows: 5_000)
```

Opts this resource into `?limit=-1`, which returns every matching row as one page. Without the call `-1` is
rejected like any other out-of-range limit, and `-2` and `0` stay rejected with or without it.

The ceiling is mandatory — there is no argument-less form. The engine fetches one row past it and answers
`400` rather than materializing a set nobody promised would fit in memory. An unlimited request must ask for
page 1; pages of an unbounded set are meaningless.

What it costs and what comes back:

- **one query, not two.** The fetched set *is* the count, so no `COUNT(*)` is issued. The saving is the
  count, not the ordering: that single query still carries the full `ORDER BY` — your sort keys plus the
  mandatory tie-breaker — over the whole ceiling-bounded set, so `maxRows` is a promise about sort cost as
  much as about row count. Index the ordering, and see
  [Performance](/recipes/performance/) for the one sort no index on the paged table can serve.
- `meta.itemsPerPage` echoes `itemCount` — the honest value, not the requested `-1`.
- `meta.hasNextPage` and `meta.hasPreviousPage` are both `false`; `totalPages` is 1, or 0 when nothing matched.
- `links.first`, `links.last`, and `links.current` are the same URL; `next` and `previous` are `null`.
- an unlimited request that matches nothing reports `itemsPerPage: 0` — it is the row count, and the page
  holds none. Do not divide by it.
- [`ApplyPagination`](../composers/) composes the same query bounded at `maxRows + 1`, but cannot apply the
  ceiling itself — only execution can count rows. A caller executing the composed query for `limit=-1` owns
  that check.

The opt-in is per resource because it is a claim about *this* collection's size — which is why there is no
shared default for it, unlike every other guard on this page.

---

## Shared defaults <Badge type="tip" text="10.1.0" />

Every limit and guard above, and the [null order](#null-order) and the [search mode](#withsearchmode) below, can come from
a shared object instead of being retyped per configuration. Two ways in, and they compose:

```csharp
var defaults = new PaginateConfigDefaults { DefaultLimit = 25, MaxLimit = 100, MaxSearchLength = 128 };

// (a) explicit -- only the configurations naming it are affected
PaginateConfig<Product>.Create(defaults, b => b.Sortable("id", p => p.Id) /* … */);

// (b) ambient -- assign once at startup, every configuration built afterward picks it up
PaginateConfigDefaults.Shared = defaults;
PaginateConfig<Order>.Create(b => b.Sortable("id", o => o.Id) /* … */);
```

Resolution runs outward from the most specific, and the first source that has a value wins:

**a `WithLimits` / `WithGuards` / `WithX` call** → **the object passed to `Create`** → **`PaginateConfigDefaults.Shared`** → **the engine's own constant**

So a shared value is a default in the ordinary sense: never a ceiling a configuration cannot raise, and never
something that overrides a value someone wrote down. `WithLimits` also stops being mandatory once both halves
are available from somewhere — the two may even arrive from different sources, which is why the
`defaultLimit > maxLimit` check runs again at `Build()`.

Four things worth knowing:

- **`Shared` is read at `Build()` time.** Assign it before the first configuration is built; a configuration
  does not observe a later assignment. It is process-wide mutable state, so tests that assign it want the
  same treatment as [`PaginateLikeDefaults`](/recipes/testing/#watch-the-process-wide-statics) — a non-parallel collection, and
  restore it afterward.
- **`AllowUnlimited` is deliberately absent** from the object. An unbounded read is a claim about one
  resource's size, and a default that turned it on everywhere would be exactly the claim nobody can make.
- It is a `record`, so `PaginateConfigDefaults.Shared with { MaxLimit = 200 }` is the way to vary one value.
- **A shared value can be raised but not removed.** "Unset" and "explicitly none" are the same absence, so a
  configuration under a shared `MaxOffset` can raise the ceiling and cannot lift it. Put a ceiling that some
  resources must not have on those resources rather than in the shared object.
- The values are validated when a configuration is **built**, not when they are assigned — an `init` accessor
  cannot reject the way a builder method does. A nonsense value is an `InvalidOperationException` naming it.

---

## Sorting

### `Sortable`

```csharp
.Sortable("name", p => p.Name)
.Sortable("author", p => p.Author.LastName)          // navigation properties are fine
.Sortable("reviewCount", p => p.Reviews.Count)       // anything EF can translate to ORDER BY
```

Enables `?sortBy=name:ASC` and `?sortBy=name:DESC`. The selector is used as-is in `OrderBy` / `ThenBy`, so any
expression your provider can translate works. `TValue` is recorded and surfaces as the documented type in the
OpenAPI output.

**Rejects at configuration time:** a null or whitespace `name`; a null `selector`.

**Rejects at request time:** `?sortBy=` on a name that was never declared →
`400 Sort for field 'x' is not configured.`

### `DefaultSortBy`

```csharp
.DefaultSortBy("isFeatured", PaginateSortDirection.Desc)
.DefaultSortBy("published", PaginateSortDirection.Desc)
.DefaultSortBy("title")                               // Asc is the default
```

Applied in declaration order **only when the request sends no `sortBy` at all**. A request that sends `sortBy`
replaces the defaults entirely; the two never merge. Default sorts do not count against `MaxSortFields`.

A default field disabled by [`.When(false)`](#when) is skipped rather than fatal, so the resource still pages
for callers who cannot see it.

**Rejects at configuration time:** a null or whitespace `field`. The check that the field is also `Sortable`
is deferred to the end of `Create` — see [above](#create-and-what-it-defers).

### Null order <Badge type="tip" text="11.0.2" />

```csharp
.WithDefaultNullOrder(PaginateNullOrder.Last)               // every sortable field that can be null
.Sortable("lastVisit", c => c.LastVisitAt).NullsLast()      // the sortable field right before it
.Sortable("priority", c => c.Priority).NullsFirst()
```

Says where a sort puts the rows without a value. When nothing says it, the database decides, and they disagree:

| | `ASC` | `DESC` |
|---|---|---|
| PostgreSQL | last | **first** |
| SQLite, a plain `IQueryable`, SQL Server (by its documentation) | **first** | last |

`NullsLast()` puts them at the end of the list and `NullsFirst()` at its start, whichever direction the request sorts in. A
[`DefaultSortBy`](#defaultsortby) of the field follows it too. The order belongs to the resource: a request cannot ask for
another one.

- **Which fields the default reaches.** The ones that can be null: the type is nullable, or the value is read through a
  member that is, as in `p => p.Category!.Name`. A field with an order of its own keeps it, and the tie-breaker is left
  alone. A computed value counts by its type, so put `NullsLast()` on an aggregate that is an `int` in C# and still null in
  SQL. A reference type from code without nullable annotations counts as nullable.
- **For the whole application.** Set `NullOrder` in the [shared defaults](#shared-defaults). A configuration that wants the
  database's own order back calls `WithDefaultNullOrder(PaginateNullOrder.ProviderDefault)`.
- **What it costs.** Where one of the four above already sorts that way, the query does not change. Elsewhere, and on any
  other database, the null test becomes a sort key of its own, in front of the value:

```sql
ORDER BY p."LastVisitAt" IS NULL, p."LastVisitAt" DESC, p."Id"
```

An index on the column alone does not serve that. On PostgreSQL this is `NullsLast()` with `DESC` and `NullsFirst()` with
`ASC`; [the index for it](/recipes/performance/#index-the-sort-including-the-tie-breaker) is on the performance page.

CockroachDB is reached through the PostgreSQL provider, and by default it sorts nulls the opposite way. The engine cannot
tell the two apart, so `NullsLast()` does nothing for an ascending sort there, and neither does `NullsFirst()` for a
descending one. Its session variable `null_ordered_last` gives it PostgreSQL's order; that combination is not tested here.

**Rejects at configuration time:** `NullsFirst()` or `NullsLast()` with no sortable field right before it →
`InvalidOperationException`, `NullsLast must be called immediately after the Sortable field it is for.` `ShowBadge` and
`When` may stand between the two. `DefaultSortBy` may not, because the call would read as its own.

### `WithTieBreaker`

```csharp
.WithTieBreaker(p => p.Id)
```

Appends a unique key as the **final** ordering key on every query, whether the sort came from the request or
from the defaults, and regardless of `MaxSortFields`.

This is what makes offset paging correct. Rows that compare equal on the primary sort have no defined order
between them, so without a tie-breaker the database is free to return them differently for `page=1` and
`page=2` — the same row appears twice, or never. Any unique column fixes it.

**This call is required.** A configuration without it does not build:

> A pagination configuration requires `WithTieBreaker(...)`: offset paging over a non-unique order can return
> the same row on two pages and skip another. Pass the entity's primary key, e.g., `WithTieBreaker(x => x.Id)`.

It is required outright rather than "a `DefaultSortBy` **or** a tie-breaker", because the weaker rule does not
hold: a default-sort field can be switched off per caller by [`When`](#when), so a configuration whose only
default is disabled would pass that check and still have nothing to order by.

Until `10.1.0` this was a runtime `400` on every request such a configuration could not order. That reported a
configuration defect as a client error, and it stayed invisible for as long as every caller happened to send
`sortBy` — which is exactly the condition under which the paging was silently non-deterministic anyway.

**Rejects at configuration time:** a null `selector`; its absence, as above.

---

## Searching

### `Searchable`

```csharp
.Searchable("name", p => p.Name)
.Searchable("description", p => p.Description)        // string? is fine
.Searchable("authorName", p => p.Author.DisplayName)
```

The selector must return `string?`. Every searchable field participates in `?search=` — the criteria are
`OR`-ed together and the whole group is `AND`-ed with the filters — and each can be addressed individually
via `?searchBy=`.

A part of a number is found through its text, `.Searchable("rank", p => p.Rank.ToString())`. No index on the column serves
that; for a whole number use the method below.

**Rejects at configuration time:** a null or whitespace `name`; a null `selector`.

**Rejects at request time:** `?search=` against a config with no searchable field at all →
`400 Search is not configured for this resource.`

### `SearchableValue` <Badge type="tip" text="11.0.2" />

```csharp
.Searchable("customer", o => o.CustomerName)
.SearchableValue("number", o => o.Number)             // ?search=1042 finds order 1042
```

Finds a row by the **whole value** of a field that is not a text: an order number, a date, an enum, an id. The term is read
like a [filter value](../query-string/#value-formats) of the same type and compared like `$eq`, so an index on the column
serves it:

```sql
WHERE "o"."CustomerName" LIKE @p ESCAPE '\' OR "o"."Number" = @p1
```

- **A term that is no value of the type** leaves this field out, so `?search=novak` looks at the name alone. When that leaves
  no field at all, the page is empty; it is not an error.
- **The length guards still apply to the term.** Under `WithMinSearchLength(3)` nobody can search for order 7.

**Rejects at configuration time:** a null or whitespace `name`; a null `selector`; a type nothing can read a value into, such as
a collection or an entity → `InvalidOperationException`, `SearchableValue needs a type a value can be read into; …`

### `SearchableWhere` <Badge type="tip" text="11.0.2" />

```csharp
.SearchableWhere("tag", (p, term) => p.Tags.Any(t => PaginateFunctions.Matches(t.Name, term)))
```

Finds a row by a **condition of your own** over the row and the term. It reaches what a single text of the row cannot: a
text in a child row, as above, or a function of the database, such as
[the full-text search of PostgreSQL](/integrations/postgresql/#full-text-search).

- It joins the other searched fields with `OR`, and `searchBy`, [`When`](#when), and [`Describe`](#describe) treat it like
  any of them.
- The term comes trimmed and within the length guards, and it is sent as a parameter.
- The database has to be able to translate the condition. On a plain `IQueryable` it runs as you wrote it, so
  `p.Category!.Name == term` throws there for a row without a category. `Matches` does not.

**Rejects at configuration time:** a null or whitespace `name`; a null `condition`; a wrong call of `Matches`, see below.

### `PaginateFunctions.Matches` <Badge type="tip" text="11.0.2" />

`Matches(text, value)` is the comparison `search` itself makes: `text` contains `value`, by the
[strategy](#withlikestrategy) of this configuration, with `%` and `_` taken literally, and a null never matches. It exists only
inside a condition given to [`SearchableWhere`](#searchablewhere) or [`FilterableWhere`](#filterablewhere), where the engine
replaces the call before the query runs.

Do not write `p.Name.Contains(value)` instead. It ignores `.UsePostgreSql()`, so it tells upper case from lower case on
PostgreSQL, and [`WithMinSearchLength`](#withminsearchlength) does not apply to it.

The second argument has to be the condition's own value, unchanged. Anything else, such as `term.Trim()`, is an
`InvalidOperationException` while the configuration is built.

### `WithSearchMode` <Badge type="tip" text="11.0.2" />

```csharp
.WithSearchMode(PaginateSearchMode.AllWords)
.WithSearchMode(PaginateSearchMode.AllWords, maxWords: 4)
```

Says how the term is read.

| Value | What `?search=novak brno` finds |
|-------|------|
| `Phrase` (default) | rows where one field contains `novak brno`, the space included |
| `AllWords` | rows where **each word** is in at least one searched field, for example the name in one and the city in another |

- **Words** are split at white space of any kind. There is no way to hold two of them together.
- **At most `maxWords`**, 8 unless you say otherwise, counted as sent:
  `400 Search term must not have more than N words.` A word sent twice reaches the database once.
- **[`WithMinSearchLength`](#withminsearchlength) asks the longest word**, so `?search=jan n` still runs under a minimum of 3:
  `400 Search term must have a word of at least N characters.`
- [`SearchableValue`](#searchablevalue) and [`SearchableWhere`](#searchablewhere) get one word at a time.
- Filters do not change: `$ilike:novak brno` is one text either way.
- **For the whole application**, set `SearchMode` and `MaxSearchWords` in the [shared defaults](#shared-defaults).

[Searching by words](../query-string/#searching-by-words) has the SQL. The mode belongs to the resource: a request cannot ask
for the other one.

**Rejects at configuration time:** `maxWords` below 1 → `ArgumentOutOfRangeException`.

### `IgnoreSearchByInQueryParam`

```csharp
.IgnoreSearchByInQueryParam()
```

Drops `searchBy` from the contract. `search` then always spans every searchable field, a supplied `searchBy`
is neither applied nor validated, the OpenAPI transformer stops emitting the parameter, and
[`meta.searchBy`](../response/#meta) stays `[]` even when a search ran. Use it when letting callers name
individual fields would disclose which columns exist.

**Rejects:** nothing.

---

## Filtering

### `Filterable`

```csharp
.Filterable("status", p => p.Status, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
.Filterable("price",  p => p.Price,
    PaginateFilterOperator.Eq,
    PaginateFilterOperator.GreaterThanOrEqual,
    PaginateFilterOperator.LessThanOrEqual,
    PaginateFilterOperator.Between
)
.Filterable("categoryName", p => p.Category.Name, PaginateFilterOperator.Eq, PaginateFilterOperator.ILike)
```

The operator list is the allowlist **for that field**. `?filter.price=$ilike:x` against the declaration above
is a `400`, because `ILike` was granted to `categoryName` and not to `price`.

Grant operators deliberately rather than passing the full set. Each one is a query shape the database has to
serve, and `$ilike` on an unindexed text column is a sequential scan any caller can trigger at will.

A field declared here can be read through its filter even when the response leaves it out; see
[What is addressable, and how](/guide/configuration/#what-is-addressable-and-how).

`TValue` decides how raw strings are parsed and which operators the engine can build at all: the string
pattern operators need a `string` field, `$contains` needs a string or a collection, and the comparisons need
a type that carries an ordering. Granting one the type cannot carry is a configuration error, not a request
error, so `Build()` refuses it.

**Rejects at configuration time:**

- a null or whitespace `name`; a null `selector`
- an **empty** `operators` list → `ArgumentException`, `At least one filter operator must be configured.` — this is the *explicit* signature only; omitting the argument entirely selects the shorthand below
- an operator the field's `TValue` cannot carry → `InvalidOperationException` at `Build()`, naming the field, the operator and the type. Only the explicit signature can produce this; the shorthand below derives a buildable set

**Rejects at request time:** an operator this field does not grant, the value-count guards and the
value-conversion errors in [Errors](../errors/#filter-operators).

### Operator defaults by type

Omit the operator list and the field is granted every operator the engine can build for `TValue`:

```csharp
.Filterable("age", p => p.Age)                 // Eq, In, Gt, Gte, Lt, Lte, Between
.Filterable("name", p => p.Name)               // Eq, In, Null, StartsWith, Contains, ILike
.FilterableMany("tag", a => a.Tags, t => t.Name)
```

| `TValue` | Derived operators |
|----------|-------------------|
| `string` | `Eq`, `In`, `Null`, `StartsWith`, `Contains`, `ILike` |
| `bool` | `Eq` |
| numbers, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, and [registered types](/integrations/custom-types/) with an ordering of their own | `Eq`, `In`, `GreaterThan`, `GreaterThanOrEqual`, `LessThan`, `LessThanOrEqual`, `Between` |
| `Guid`, `char`, enums | `Eq`, `In` |
| anything else | `ArgumentException` at configuration time — the shorthand never guesses |

`Null` joins the set exactly when the engine can express it: for reference types always, for value types only
through `Nullable<T>`. So `p => p.Age` (an `int`) has no `$null`, and `p => p.RetiredOn` (a `DateOnly?`) does.

Ranges are deliberately withheld from `string`, `Guid`, `char`, and enums. They *translate* — the engine has a
stand-in for each — but the ordering is then the database's collation or byte order rather than anything you
chose, which is rarely what a range filter is being asked for. Grant them explicitly when it is.

Two consequences worth knowing before reaching for the shorthand. A field declared this way **widens when the
library does**: a release that adds an operator to one of these rows grants it to every shorthand field on
rebuild, and any such release says so in its notes. And the derived set is the whole allowlist, so the advice
above still holds — `$ilike` on an unindexed text column is a sequential scan whether you typed the operator
or the type implied it. On a large table, list what you actually serve.

The derivation is public, which is the middle road between the two signatures — start from the set and adjust:

```csharp
.Filterable("price", p => p.Price, PaginateFilterOperators.For<decimal>())
.Filterable("score", p => p.Score, [.. PaginateFilterOperators.For<int>(), PaginateFilterOperator.Null])
```

`PaginateFilterOperators.For(Type)` is the reflection-typed counterpart, for a config assembled dynamically.

One ordering requirement comes with it: the derivation reads the process-wide type registry, so a type from an
add-on package only resolves once that package has registered it. A `static readonly` config using the
shorthand on a NodaTime type will throw during type initialization if it is built before `UseNodaTime()` (or
`PaginateNodaTime.Register()`) runs. Register first, or give such a field the explicit operator list.

### `FilterableMany`

Filters the entity by a value on **any element** of a child collection, translated to an `Any(...)` predicate:

```csharp
// ?filter.tag=$eq:dotnet  → articles that have at least one tag named "dotnet"
.FilterableMany(
    "tag",
    a => a.Tags,
    t => t.Name,
    PaginateFilterOperator.Eq,
    PaginateFilterOperator.In,
    PaginateFilterOperator.ILike
)

// ?filter.reviewerId=$in:a,b → orders reviewed by any of these people
.FilterableMany("reviewerId", o => o.Reviews, r => r.ReviewerId,
    PaginateFilterOperator.Eq, PaginateFilterOperator.In
)
```

The first lambda selects the collection, the second selects the value on one element. The operator applies to
that value inside the `Any`, so `$in:a,b` means *has an element matching a **or** b*.
[`$not`](../query-string/#not-—-negation) applies there too: `$not:$eq:a` means *has an element other than a*, not
*has no a*.

Two criteria on the same `FilterableMany` field become **two independent `EXISTS` clauses**, so different
elements may satisfy each — `?filter.tag=$eq:dotnet&filter.tag=$eq:efcore` matches an article carrying both
tags, not an impossible single tag named both things.

For a field that already **is** a collection on the entity — an array column — use plain `Filterable` with
`PaginateFilterOperator.Contains` instead. There `$contains:a,b` means the collection holds **both**.

**Rejects at configuration time:** a null or whitespace `name`; a null on either selector; an empty
`operators` list, same message as `Filterable`.

### `FilterableWhere` <Badge type="tip" text="11.0.2" />

```csharp
// ?filter.person=$eq:nov        → either name contains "nov"
.FilterableWhere<string>("person", (c, value) =>
    PaginateFunctions.Matches(c.FirstName, value) || PaginateFunctions.Matches(c.LastName, value)
)

// ?filter.starsByAnn=$eq:5      → one review that is both by ann and five stars
.FilterableWhere<int>("starsByAnn", (p, stars) =>
    p.Reviews.Any(r => r.Reviewer == "ann" && r.Rating == stars)
)
```

A filter with a **condition of your own** over the row and the value of the request. It answers what the operators cannot: one
filter over several columns, or two things that have to hold for the same child row, which
[two `FilterableMany` filters](../query-string/#fields-that-are-not-columns) do not ask.

- **`$eq` is the only operator**, whatever the condition does with the value; `$ilike:nov` on such a field is a `400`. `$not`,
  `$and`, and `$or` work around it as on any other field. [`Describe`](#describe) is the place to tell a client what the field
  means.
- **`TValue` has to be written out**, because the compiler cannot infer it. It decides how the value is parsed, as in
  `Filterable`, and the value is sent as a parameter.
- **A text is measured.** It must not be empty nor longer than `MaxSearchLength`, and where it goes to
  [`Matches`](#paginatefunctions-matches), it has to reach [`WithMinSearchLength`](#withminsearchlength) as well. The messages
  are those of a pattern: `400 Filter 'x' pattern must be at least N characters.`
- The database has to be able to translate the condition, and on a plain `IQueryable` it runs as you wrote it; see
  [`SearchableWhere`](#searchablewhere).

**Rejects at configuration time:** a null or whitespace `name`; a null `condition`; a wrong call of
[`Matches`](#paginatefunctions-matches); [`WholeDays`](#wholedays) after it, because the condition decides what the value
means.

### `WholeDays` <Badge type="tip" text="11.0.2" />

```csharp
var prague = TimeZoneInfo.FindSystemTimeZoneById("Europe/Prague");

.Filterable("createdAt", p => p.CreatedAt).WholeDays(prague)
.Filterable("importedAt", p => p.ImportedAt).WholeDays()     // days in UTC
```

Makes a date without a time stand for its **whole day** on the field declared immediately before it. A date picker
sends exactly such values: `?filter.createdAt=$eq:2026-08-23` then matches everything of August 23 in Prague, and
`$btw:2026-08-01,2026-08-31` includes the last day to its end.
[Whole days](../query-string/#whole-days) lists what each operator does with a date.

Without the call a date is midnight in UTC on a `DateTime` or `DateTimeOffset` field, so `$eq` finds next to nothing and
`$btw` loses the last day, both without an error. On a NodaTime `Instant` it is a `400`.

- **Which fields.** `DateTime`, `DateTimeOffset`, and NodaTime's `Instant` and `LocalDateTime`, nullable or not, declared
  with `Filterable` or `FilterableMany`. A type of your own works when it has the comparison operators and its parser
  reads `2000-01-01T00:00:00Z`, or the same without the `Z`.
- **Which zone.** The one your users mean by "a day", usually that of the organization. Days on which the clock changes have
  their 23 or 25 hours. A client that wants the day of its own user, wherever that is, sends two timestamps instead.
- **Where the zone has no effect.** A `LocalDateTime` holds a local time already. For a `DateTime` column that stores local
  time rather than UTC, call `WholeDays()` without a zone, because its midnight is then the midnight in the column.
- **When the zone is read.** When the config is **built**. A config that takes the zone from the user must not be shared
  with a user in another one, so add the zone to the key of [the cache](/recipes/#cache-the-variants-do-not-rebuild-per-request).

Each day listed for `$in` is a condition of its own with two parameters, so the days are added up over the whole request.
More than `maxFilterValues` of them are `400 Too many days in '$in'; at most N are allowed in one request.`

**Rejects at configuration time:**

- a null `zone`
- no filterable field right before it → `InvalidOperationException`,
  `WholeDays must be called immediately after a Filterable or FilterableMany field.`
- a field that holds no date with a time, such as `string`, `DateOnly`, or `LocalDate`, or that cannot be compared, such as
  `OffsetDateTime` → `InvalidOperationException`, `WholeDays needs a field that holds a date with a time and can be compared; …`

---

## Nested attributes

A selector may cross a navigation, and a field name is opaque to the engine — so the convention is to spell
the path out with dots:

```csharp
.Filterable("author.name", a => a.Author!.Name)
.Sortable("author.name",   a => a.Author!.Name)
.Searchable("author.name", a => a.Author!.Name)
.FilterableMany("order.product", c => c.Orders, o => o.Product!.Name)
```

`?filter.author.name=$eq:ann`, `?sortBy=author.name:ASC` and `?searchBy=author.name` then behave like any
other field: there is nothing to register, because EF derives the join from the navigation in the lambda.
Nothing stops you calling the field `authorName` — the dotted form is a convention, and the one the generated
OpenAPI parameter list reads best in.

A row whose intermediate is `null` is treated the way the database treats it: the join yields no value, so a
comparison does not match, a search skips the row, a sort orders it as null, and `$null` **does** match. That
holds on a plain `IQueryable` too — see [Testing without a database](/recipes/testing/).

In memory it covers a plain chain of properties only. A selector that does more on the way, such as the cast in
`p => (int?)p.Category!.Id`, throws a `NullReferenceException` there for a row without a category, while a
database answers normally.

One thing that shape cannot express: `$null` on a **value-typed** nested member. `p => p.Category!.Id` is an
`int`, and both legs answer "no row is null" from that declared type — the shorthand does not even grant the
operator. Filter the nullable foreign key instead (`p => p.CategoryId`), which is what "has no category"
actually means in the model.

---

## Documentation and access control

### `ShowBadge`

```csharp
.Sortable("slug", p => p.Slug).ShowBadge("Public", "language-public")
.Searchable("title", p => p.Title).ShowBadge("Beta")     // no class → neutral chip
```

Attaches a label to **the field declared immediately before it**, surfaced in the generated OpenAPI metadata.
It has no effect on what the engine accepts.

The optional CSS class is emitted **verbatim** and not validated: which classes an API reference UI keeps is
that UI's rule, not the library's. With Scalar, only a `language-*` class survives its sanitizer on inline
`<code>`. See [OpenAPI → Badges](/integrations/aspnetcore/openapi/#badges) for how it renders and how to
color it.

**Rejects at configuration time:**

- a null or whitespace `name`
- no preceding field → `InvalidOperationException`,
  `ShowBadge must be called immediately after a Sortable, Searchable, or Filterable field.`

### `Describe` <Badge type="tip" text="11.0.2" />

```csharp
.Filterable("createdAt", p => p.CreatedAt).Describe("Publication time in UTC.")
```

Says what **the field declared immediately before it** means. The text is in the field's
[metadata](#reading-the-configuration-back) and in the generated OpenAPI document, see
[OpenAPI → Descriptions](/integrations/aspnetcore/openapi/#descriptions). It has no effect on what the engine accepts.

It belongs to one declaration: a field that is both sortable and filterable is described at each of them.

**Rejects at configuration time:**

- a null or whitespace `description`
- no field right before it → `InvalidOperationException`,
  `Describe must be called immediately after the Sortable, Searchable, or Filterable field it is for.` `ShowBadge` and `When`
  may stand between the two. `DefaultSortBy` may not, because the call would read as its own.

### `When`

```csharp
.Filterable("isHidden", a => a.IsHidden, PaginateFilterOperator.Eq)
    .When(currentUserIsAdmin).ShowBadge("Admin only", "language-admin")
```

Marks the preceding field conditional. When the boolean is `false` the field behaves at query time exactly as
if it were **not configured** — and the `400` a caller gets is worded *identically* to the one for a field
that does not exist. That is deliberate: the existence of an admin-only field is not disclosed to callers who
cannot use it. It is not a bug to be fixed by returning a more helpful message.

The field stays in the OpenAPI output either way, which keeps the documented surface the widest one and is why
the pairing with `ShowBadge` is enforced: a restriction nobody can see in the docs is a support ticket waiting
to happen.

The library stays auth-agnostic — you evaluate the boolean from a role, a claim, a tenant, a feature flag.
Because it is captured when the config is **built**, per-user gating means one cached config per role rather
than one per request. See [Recipes → role-based configurations](/recipes/#role-based-configurations).

**Rejects at configuration time:**

- no preceding field → `InvalidOperationException`,
  `When must be called immediately after a Sortable, Searchable, or Filterable field.`
- no paired `ShowBadge` — deferred to the end of `Create`, see [above](#create-and-what-it-defers)

::: warning A later redeclaration takes the gate with it
Declaring the same name twice for the same kind [replaces the earlier declaration
silently](#create-and-what-it-defers), and the thing being replaced may be this gate: a second
`.Filterable("isHidden", …)` with no `.When(...)` leaves an **ungated** field, and the `ShowBadge` check
above passes trivially because it only inspects the declarations that survived. If a conditional field
stops being conditional, look for a second declaration of the same name before looking anywhere else.
:::

---

## Pattern matching

### `WithLikeStrategy` <Badge type="tip" text="10.1.0" />

```csharp
.WithLikeStrategy(PaginateLikeDefaults.Portable)
```

Gives this configuration its own `IPaginateLikeStrategy`, used for every `search` and every `$ilike` / `$sw` /
`$contains` filter built from it. Unset by default, in which case the process-wide
`PaginateLikeDefaults.Strategy` applies — so nothing changes for a configuration that does not call this.

The core package has `PaginateLikeDefaults.Portable`. The `.PostgreSql` package has `NpgsqlLikeStrategies.ILike`, which is
what `UsePostgreSql()` registers, and two for [ignoring diacritics](/integrations/postgresql/#ignoring-diacritics):
`Unaccent` and `UnaccentWith(...)`.

It exists because `UseLikeStrategy(...)` and `UsePostgreSql()` assign a **process-wide static**. A host holding
two `DbContext`s on different providers cannot have both, and a strategy cannot decide for itself either:
`BuildLike(value, pattern)` is handed no provider and no context to dispatch on. Naming the strategy on the
configuration that targets a given provider is the way out, and it is resolved per query, so the composed SQL
for a configuration that sets none is unchanged.

```csharp
// The PostgreSQL-backed resource follows the process-wide ILIKE; the SQL Server one keeps portable LIKE.
var invoices = PaginateConfig<Invoice>.Create(b => b
    .WithLimits(25, 100)
    .WithTieBreaker(i => i.Id)
    .WithLikeStrategy(PaginateLikeDefaults.Portable)
    .Filterable("reference", i => i.Reference)
);
```

The same strategy also decides the `$op:` example the OpenAPI transformer publishes for that resource's filter
parameters, so the document follows the configuration rather than the static.

**Rejects at configuration time:** a null `strategy` → `ArgumentNullException`.

See [PostgreSQL → A strategy of your own](/integrations/postgresql/#a-strategy-of-your-own) for writing one.

---

## Providers

`IPaginateConfigProvider<TEntity>` is how the ASP.NET Core integration finds a config to document. You
implement only the typed `GetConfig()`; the non-generic member comes from a default interface implementation.

```csharp
public sealed class ProductPaginateConfigProvider : IPaginateConfigProvider<Product> {

    public readonly static PaginateConfig<Product> Config = PaginateConfig<Product>.Create(b => b
        .WithLimits(25, 100)
        .Sortable("name", p => p.Name)
        .WithTieBreaker(p => p.Id)
    );

    public PaginateConfig<Product> GetConfig() => Config;

}
```

The OpenAPI transformer resolves the provider from DI and activates it with `ActivatorUtilities.CreateInstance`
only when nothing is registered, so a provider with a parameterless constructor works without being registered.
Register it when its constructor needs services, or when the provider is worth sharing — a registered
instance is the one the transformer asks, and an instance it activated itself it also disposes.

## Reading the configuration back

Every config exposes its own metadata through `IPaginateConfig`, which is how the OpenAPI transformer
documents itself and is equally available to you — for a `/meta` endpoint, an admin UI, or a contract test:

```csharp
IPaginateConfig meta = provider.GetConfig();

meta.DefaultLimit;        // int
meta.MaxLimit;            // int
meta.DefaultSortBy;       // IReadOnlyList<PaginateSort>                 — Field + Direction
meta.SortableFields;      // IReadOnlyList<PaginateFieldMetadata>        — Name, Type, Badge?, Description?, NullOrder
meta.SearchableFields;    // IReadOnlyList<PaginateFieldMetadata>
meta.FilterableFields;    // IReadOnlyList<PaginateFilterFieldMetadata>  — + allowed Operators
meta.MaxFilterValues; meta.ContainsLimit; meta.MaxFilterConditions; meta.MaxSortFields; meta.MaxSearchLength;
meta.SearchMode; meta.MaxSearchWords;
meta.IgnoreSearchByInQueryParam;
```

Conditional fields appear in these lists **regardless of their condition** — the metadata is the documented
surface, not the per-caller one.

Four small records carry that metadata, and you will hold them if you build anything off a config:

| Type | Members | What it is |
|------|---------|------------|
| `PaginateSort` | `Field`, `Direction` | One entry of `DefaultSortBy`. `Direction` is a `PaginateSortDirection` (`Asc` / `Desc`). |
| `PaginateFieldMetadata` | `Name`, `Type`, `Badge?`, `Description?`, `NullOrder` | A sortable or searchable field. `Type` is the selector's CLR type, which is what decides the documented type name and the example value; on a searchable field it is `string` unless [`SearchableValue`](#searchablevalue) declared it. `Description` is the text given to [`Describe`](#describe). `NullOrder` is where a sort puts nulls, the configuration's [default](#null-order) included. |
| `PaginateFilterFieldMetadata` | `Name`, `Type`, `Badge?`, `Description?`, plus `Operators` and `WholeDayZone?` | A filterable field. `Operators` is that field's allowlist, as a **set** — it carries no order, so sort it yourself if you are rendering it. `PaginateFilterOperators.GetToken` turns one into what a request writes, `$gte` for `GreaterThanOrEqual`. `WholeDayZone` is the zone given to [`WholeDays`](#wholedays), and `null` where a date means no whole day. |
| `PaginateBadge` | `Name`, `CssClass?` | What [`ShowBadge`](#showbadge) attached. `CssClass` is `null` for a badge declared without one. |

`Type` is the raw CLR type, not a display name — a nullable field reports `Nullable<int>`, and it is up to
you to unwrap it. The OpenAPI transformer does exactly that, and
[its table](/integrations/aspnetcore/openapi/#types-and-examples) is a reasonable mapping to copy if you are
rendering the same metadata somewhere else.

## Checking the configuration

### `FindProblems` <Badge type="tip" text="11.0.2" />

```csharp
IReadOnlyList<PaginateConfigProblem> problems = config.FindProblems(db.Products);
```

Translates every declared field to SQL, with every operator it allows, and returns what is wrong. An empty list means
that all of it works. It belongs in a test: [Testing](/recipes/testing/#test-that-every-field-works) has one.

It runs no query and opens no connection. The fields [`When(false)`](#when) switched off are checked as well.

| `Kind` | What it means | What a caller would get |
|---|---|---|
| `NotTranslatable` | The database provider cannot translate the sort, the search, or the filter: a method of your own, a `[NotMapped]` property, a `DateTimeOffset` range on SQLite. | `500` |
| `AlwaysRejected` | The engine refuses every value, e.g., because nothing [reads the type](/integrations/custom-types/), or because `$btw` needs two values and `WithGuards` allows one. | `400` |
| `TieBreakerNotUnique` | The model has no key and no unique index over the tie-breaker alone, or the column can be null. | a row on two pages, another on none |
| `TextOrderedEnum` | A range over an enum the model stores as text, which is [compared alphabetically](/reference/query-string/#lt-lte-gt-gte-—-comparisons). | the wrong rows |
| `DuplicateField` | The same name is declared twice for the same purpose, and [only the last one counts](#create-and-what-it-defers). | the field you did not mean |
| `NotChecked` | No sample value fits a type of your own, so the filter was not tried. | not known |

A problem has the `Field` it is about, which is `null` for the tie-breaker, the `Kind`, and a `Message` with the operators
and the reason. The message can quote the query and the model, so keep it out of responses.

**Pass the source the endpoint pages over**, with its joins and projections, on a context of the provider you deploy on.
Another provider answers for itself: SQLite refuses dates that PostgreSQL takes, and the in-memory provider of EF Core
takes nearly everything.

**Not every kind has to be a mistake.** Overriding a shared declaration on purpose is a `DuplicateField`, and a unique
constraint only the database knows leaves a `TieBreakerNotUnique`. Leave such a kind out in the test.

**What it does not find:**

- what only an execution shows, e.g., a value the driver refuses, such as a `DateTime` in
  [`timestamp without time zone`](/integrations/postgresql/#datetime-in-a-timestamp-column);
- a slow query or a missing index;
- a tie-breaker that is not a plain property of the entity, or that a join repeats;
- a projection to a response type. That one fails on every request, so any test of the endpoint finds it.

**Rejects:** a `null` source → `ArgumentNullException`; a source that is not a query of an EF Core context →
`ArgumentException`. A source that does not translate by itself throws EF Core's own exception.
