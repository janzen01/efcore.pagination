# Performance and indexing

Pagination turns a screen into a query shape your database will serve thousands of times, and the config is
where that shape gets decided. This page is what to index, what a page actually costs, and where the design
stops being cheap.

## What one request costs

Every page is **two queries**: a `COUNT(*)` over the filtered set, then the page fetch. They share the same
`WHERE`, so a filter that is expensive is expensive twice.

There is one saving built in: when the count comes back `0`, the second query is **never sent**. A filter that
cannot match anything therefore costs exactly one count, and a page past the end costs the same.

An [unlimited read](/reference/configuration/#allowunlimited) is the exception to the whole paragraph: it is
**one** query and no count at all, because the rows it fetches *are* the count. It is not free, though — that
single statement still orders the entire ceiling-bounded set, so everything under *Index the sort* applies to
it with `maxRows` in place of `limit`.

The count is usually the expensive half. It cannot use `LIMIT` to stop early — it has to resolve the whole
matching set, however large — while the page fetch stops after `limit` rows once the ordering is satisfied by
an index.

## Index what you exposed, not what you query

The config is a published list of query shapes. Read it as an index checklist:

- every **`Sortable`** field is an `ORDER BY` a client can ask for;
- every **`Filterable`** field is a `WHERE` clause, and every operator you granted is a different predicate
  against it;
- every **`Searchable`** field is a `LIKE '%term%'` — which no ordinary B-tree index can serve — and one per word where the
  search is [read word by word](/reference/configuration/#withsearchmode). A
  [`SearchableValue`](/reference/configuration/#searchablevalue) field is an equality, which an ordinary index does serve;
- every condition of [`SearchableWhere`](/reference/configuration/#searchablewhere) and
  [`FilterableWhere`](/reference/configuration/#filterablewhere) is exactly the predicate you wrote.

The ones that hurt are the ones you granted without meaning to. `$ilike` on an unindexed text column is a
sequential scan any caller can trigger, on demand, as often as they like. Granting `Eq` and `In` and stopping
there is a performance decision, not just a security one.

Five cases where the predicate the engine emits is not the one the checklist above suggests:

| Shape | What is emitted | Index consequence |
|-------|-----------------|-------------------|
| `$sw` on a string, **portable** strategy | `col LIKE 'Wid%'` | the one anchored pattern the engine produces, and a B-tree (`text_pattern_ops` on PostgreSQL, or a C-locale database) serves it as a range scan |
| `$sw` after `.UsePostgreSql()` | `col ILIKE 'Wid%'` | PostgreSQL serves `ILIKE` from a B-tree **only when the pattern starts with non-alphabetic characters** ([§11.2](https://www.postgresql.org/docs/current/indexes-types.html)), so an alphabetic prefix drops to a sequential scan. A digit-leading SKU, order number or phone prefix is unaffected. Registering the strategy is what makes that choice — see [PostgreSQL](/integrations/postgresql/) |
| `$ilike` / `$contains` on a string | `col LIKE '%term%'` | never index-servable by a B-tree under either strategy. A `pg_trgm` GIN or GiST index is the answer on PostgreSQL, for both strategies — but **never on a column with a nondeterministic collation**, where it [loses rows](/integrations/postgresql/#one-process-two-providers) |
| any pattern match under `NpgsqlLikeStrategies.Unaccent` | `unaccent(col) ILIKE unaccent('%term%')` | no index can serve it. `UnaccentWith` and an [index over a function of your own](/integrations/postgresql/#an-index-for-it) can |
| `$contains` on a **collection** | one predicate per value, `AND`-ed: `value = ANY(col)` on a PostgreSQL array column, `col @> to_jsonb(value)` on a `jsonb` list | a PostgreSQL `array_ops` GIN index indexes `&&`, `@>`, `<@` and `=` over two arrays, not a scalar against an array column, so it does not serve the first, and the array is unnested per row. A GIN index on the `jsonb` column serves the second. The SQL text grows with the caller's value count in both |

On PostgreSQL, `$contains` over values projected from a navigation (`r => r.Slots.Select(s => s.StartsAt)`) is one
subquery per value, and [JIT compilation](https://www.postgresql.org/docs/18/jit-decision.html) can take far longer than
running them. The server compiles a statement whose estimated cost is above `jit_above_cost`, and the estimate is far
too high for a table without statistics. Measured over a table of four rows that was never analyzed: 900 values ran into
the 30-second command timeout on the official PostgreSQL 18.6 image, which comes with JIT, and take about 20 ms on a
server without it. The default limit of 100 values [in the whole request](/reference/configuration/#withcontainslimit)
stays well below that. To raise it on such a field, run `ANALYZE` after filling a table, or turn JIT off for the
application with `Options=-c jit=off` in the connection string.

`$in` is the well-behaved one: the whole list is sent as a **single** collection parameter, so one SQL shape
and one plan-cache entry serve every cardinality. That is deliberate and is not configurable — EF Core 10's
`UseParameterizedCollectionMode` and `EF.Constant(...)` do not reach it, because the engine wraps the array in
`EF.Parameter` before EF sees it. Without the wrap the values would be inlined as literals and you would get
one statement per distinct list length instead. The emitted shape is `col = ANY(@p)` on PostgreSQL and
`col IN (SELECT value FROM json_each(@p))` on SQLite, identical at 3, 30, and 100 values.

On SQLite, `$eq` and `$in` over `TimeOnly`, `TimeSpan`, `float`, `double`, and `ulong` are the exception. EF Core's
SQLite provider writes some of these values differently into JSON than into a column, so the two do not compare equal,
and a list parameter, a stored collection, and an owned document are all JSON. The engine cannot tell where a value
comes from, so there it compares the value with both forms:

```sql
WHERE "p"."OpensAt" IN (@p, @p1) OR "p"."OpensAt" IN (SELECT "p0"."value" FROM json_each(@p2) AS "p0")
```

`$eq` sends the same statement for its one value. The SQL text then does follow the length of the list, and every value
counts against the [32 766 parameters](https://www.sqlite.org/limits.html#max_variable_number) SQLite takes in a
statement. An index on the column serves both halves. The values written in two ways are:

- a `TimeOnly` on a whole second: `10:30:00` in the column and `10:30:00.0000000` in JSON;
- a `TimeSpan` under ten hours (`01:00:00` and `1:00:00`), a day or longer (`1.12:00:00` and `1:12:00:00`), or with a
  fraction of fewer than seven digits (`11:00:00.5000000` and `11:00:00.5`);
- a `float` that gains digits when the column widens it, such as `0.1`;
- a `double` between 2^53 and 1e17 that JSON can hold as a different integer;
- a `ulong` above `long.MaxValue`. SQLite reads one out of JSON as a floating-point number, so in a stored collection or
  an owned document its nearest neighbors are found with it.

What is left on SQLite, where an operator misses a value the row does hold:

- `$eq` and `$in` over a type of your own converted to one of these five, because the engine does not see the
  conversion. `$in` misses the values above in a column, and `$eq` misses them in JSON.
- `$contains` over a stored collection of any of these types (`r => r.Times`), over a query on one
  (`r => r.Times.Distinct()`, `r => r.Times.Where(…)`), or over a projection of an owned collection mapped to JSON
  compares each value with JSON, and misses the same values. Over values projected from a navigation
  (`r => r.Slots.Select(s => s.StartsAt)`) it compares them with the column and finds them.
- A range over a `TimeOnly` held in JSON takes the row at the bound itself for a later one: `$lte:10:30:00` misses
  10:30:00, and `$gt:10:30:00` finds it.

PostgreSQL has a case of its own: `$contains` over a list of `TimeOnly` inside an owned or complex type mapped to
`jsonb` finds none of its values. The document holds `10:30:00.0000000`, and the value it is compared with is written
as `10:30:00`. Keep such a list in an array column of its own if callers filter on it.

The single parameter of `$in` needs a provider that can expand it. On SQL Server that is `OPENJSON`, which requires
database [compatibility level 130](https://learn.microsoft.com/en-us/sql/t-sql/functions/openjson-transact-sql) or
higher; this is read from Microsoft's documentation, not executed here.

**The single parameter has a cost on PostgreSQL, and it is worth knowing before you blame the index.** A
parameter's contents are invisible to the planner, so once a statement is planned generically the row estimate
for `= ANY(@p)` is a fixed guess rather than anything derived from the list you sent. Measured on a
200 000-row table with a deliberately skewed distribution, a two-value `$in` matching 2 324 rows was planned
for **37 265** — a 16× over-estimate, enough to move the planner off a plan that suits the rows actually
returned. Inlined literals would estimate almost exactly, which is the trade EF Core 10 made when it moved its
own default; this engine keeps the parameter because the alternative is a new query text, and a new plan-cache
entry, for every distinct list a client sends. If a highly selective `$in` over a large skewed table plans
badly, that is the mechanism — `pg_hint_plan`, a partial index, or splitting the query are the levers, not a
library setting.

## The first paginated call of a process is slow

Roughly **20 ms of type initializers plus JIT**, measured as ~24 ms for the first `ApplyPagination` against
0.006 ms once warm — about 3 600×. Most of it is one type: the filter parser's frozen operator tables cost
~13 ms to build, and they are built once per process, not per request.

It is a constant, not a leak, and on a long-lived host it disappears into startup. It matters in two places:
a **cold-started serverless instance**, where the first request a container ever serves pays it, and a **p99
measured across scale-out**, where every new instance contributes one slow request. If either describes your
deployment, issue one throwaway paginated query at startup — an `ApplyPagination` against an empty queryable
is enough, since it composes without touching the database — and the cost moves out of the request path.

## Index the sort, including the tie-breaker

The emitted `ORDER BY` is not what you declared — the tie-breaker is appended to it:

```sql
ORDER BY "p"."Status", "p"."Rank" DESC, "p"."Id"
```

So a covering index has to include the tie-breaker column as its **last** key, in that order, or the database
sorts anyway:

```sql
CREATE INDEX ix_products_status_rank_id ON products (status, rank DESC, id);
```

This is worth checking against a real plan rather than assuming. An index on `(status, rank)` alone looks
right and still leaves a sort node in the plan, because two rows tied on both still need ordering by `id`.

Sorts your callers actually send are worth indexing; the full cross-product of `Sortable` fields is not. Look
at what the clients ask for before adding five indexes.

**A null order needs an index of its own.** Where the database would put nulls on the other side,
[`NullsLast()` and `NullsFirst()`](/reference/configuration/#null-order) add a sort key in front of the column, and the index
has to start with it:

```sql
-- PostgreSQL: ORDER BY p."LastVisitAt" IS NULL, p."LastVisitAt" DESC, p."Id"
CREATE INDEX ix_customers_last_visit ON customers ((last_visit_at IS NULL), last_visit_at DESC, id);
```

Over 1,000,000 rows on PostgreSQL 18.6, a fifth of them null, the first page of that sort took 43 ms with an index on
`(last_visit_at, id)` and 0.03 ms with this one. PostgreSQL's own `NULLS LAST` in an index does not help, because the query
does not say it that way. Ascending with nulls last is what PostgreSQL does by itself, so a plain index serves it. SQLite
takes the same kind of index for the opposite cases. SQL Server indexes no expression, only a computed column; that is not
measured here.

**One sort no index on this table can serve.** A `Sortable` whose selector crosses a navigation —
`Sortable("category", p => p.Category!.Name)` — emits a `LEFT JOIN` and then orders by a column of the *joined*
table with the tie-breaker of the paged one:

```sql
ORDER BY "c"."Name", "p"."Id"
```

No index on `products` has that as a prefix, because its leading key lives elsewhere. Deep pages are the worst
of it: `OFFSET n` on top of a join that has to be ordered first. If such a field is exposed, either keep it
shallow with [`WithMaxOffset`](/reference/configuration/#withmaxoffset), denormalize the column onto the paged
table, or leave it out of the config.

## Deep pages are the cliff

`Skip(n)` compiles to `OFFSET n`, and a database serves `OFFSET 50000` by producing fifty thousand rows and
discarding them. Cost grows with the page number, so page 1 benchmarks fine and page 500 does not.

Three responses, in increasing order of effort:

1. **Cap it.** [`WithMaxOffset(n)`](/reference/configuration/#withmaxoffset) rejects a request that would
   skip more than `n` rows. The check is arithmetic and runs before the count, so a guarded deep page
   costs no query at all — which is the point: a `400` is cheaper than the query it prevents.
2. **Raise `limit` instead of `page`.** Walking a set in 500-row pages touches the offset problem twenty
   times less often than 25-row pages do. This is what a batch export should do — see
   [Pagination without ASP.NET Core](../without-aspnetcore/).
3. **Filter instead of paging.** A client that wants the tail usually wants a different sort, not page 500.
   `?sortBy=createdAt:DESC` beats paging to the end of `createdAt:ASC`, and costs the same as page 1.

Keyset pagination avoids the problem entirely, and this library does not implement it: the contract is
`page` and `limit`, which is what makes a total count and random page access possible in the first place.

## Keep `MaxLimit` honest

`MaxLimit` is the worst case you have agreed to serve — one request, that many rows, plus whatever the
projection pulls per row. Set it against the width of the projection, not by habit. A `MaxLimit` of 1000 over
a DTO with a sub-collection is a very different promise from 1000 over four scalar columns.

## Keep the projection narrow

The strategy you pick decides how many columns cross the wire. Only
[`PaginateMapAsync`](/guide/projections/) materializes the whole entity; the other three send a `SELECT` list
built from what the DTO actually names. On a wide table that difference dwarfs anything above.

## The response repeats the query string

Everything above is about the database. One cost sits on the way out instead: every parameter the request
sent is re-emitted in all five navigation links, and again in each of the four rels of the opt-in `Link`
header. That includes parameters the library does not recognize — it carries them so client-side state
survives paging.

The measured multipliers, and why the `Link` header is the half that bites rather than the body, are on the
[response reference](/reference/response/). This page is the what-to-do-about-it half, and it only matters if
your callers send long query strings *and* you write the header:

- **Cap the request line** below your proxy's header buffer ÷ 4 — the divisor is the four rels the header
  carries, so the usable ceiling is lower than the buffer suggests.
- **Or build the [link context](/reference/response/) from a filtered parameter list**, keeping only what the
  client needs echoed back across pages.
- **Or do not write the header.** The five links in the body carry the same navigation, and the body is
  usually noise beside the rows.

## Measuring it

`ApplyPagination` composes the page query and hands it back **unexecuted**, so `ToQueryString()` gives you the
statement before it runs — no database round-trip, no log scraping:

```csharp
string sql = db.Products.ApplyPagination(request, config).Query.ToQueryString();
```

Filters, search, ordering, and `Skip`/`Take` are exactly what the engine would run, because both compose
through one code path. **The projection is not** — the composer adds no `Select`, so the `SELECT` list you see
is the whole entity rather than the narrowed one the section above is about. To measure column width, apply
your own selector to `Query` (or to the source directly) before printing. See
[Query composers](/reference/composers/) for both composers and what each validates.

To see what ran in production, where you cannot re-issue the request, log it instead:

```csharp
options.UseNpgsql(connectionString).LogTo(Console.WriteLine, LogLevel.Information);
```

Two statements per request, and both are worth putting through `EXPLAIN` once with realistic data volumes.
Values arrive as parameters rather than literals, so one plan is reused across everything your callers send —
which is good for the cache and means a plan you check once stays the plan you get.

## Shapes are not parameters

Values are parameterized; **shapes are not, and cannot be**. A request filtering `name` builds a different
expression tree from one filtering `rank`, so every distinct combination of filter fields, operators, `$not`,
connectors, sort keys and directions is its own EF compiled-query cache entry — two of them, in fact, one for
the count and one for the page. EF's cache holds on the order of a thousand entries and evicts beyond that;
measured here, a first compilation costs roughly six times a warm request, all of it CPU.

For an ordinary API this never shows up: real clients reuse a handful of shapes and everything stays cached.
It matters when a resource with many filterable fields is exposed to untrusted or merely erratic callers —
fourteen fields alone give over sixteen thousand legal field combinations, multiplied again by the operator
choice, and every one of those requests is perfectly valid. No guard can see it, because
[`WithGuards`](/reference/configuration/#withguards) counts values and fields, not distinct shapes. The lever
is the size of the config: a field you did not declare is a shape nobody can ask for.
