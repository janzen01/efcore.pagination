# PostgreSQL

```bash
dotnet add package Janzen.Pagination.PostgreSql
```

The package does exactly one thing: it swaps the strategy that decides how a pattern match reaches SQL.
[`DateTime` in a `timestamp` column](#datetime-in-a-timestamp-column) is about the database rather than the package,
and applies with or without it.

## `LIKE` vs `ILIKE`

Three things emit a pattern match: `search`, the `$ilike` / `$sw` operators, and `$contains` on a string field.
Which SQL they become is a single **process-wide** strategy.

| Strategy | Registered by | Emits | Case-insensitive? |
|----------|---------------|-------|-------------------|
| Portable *(default)* | nothing — it is the fallback | `EF.Functions.Like` → SQL `LIKE` | **whatever the engine does** — see below |
| PostgreSQL | `.UsePostgreSql()` | `NpgsqlDbFunctionsExtensions.ILike` → SQL `ILIKE` | yes — for ASCII letters only in a database with the libc `C` locale, where `novák` does not find `NOVÁK` |
| PostgreSQL, [ignoring diacritics](#ignoring-diacritics) | `.UseLikeStrategy(NpgsqlLikeStrategies.Unaccent)` | `unaccent(…) ILIKE unaccent(…)` | yes, and `novak` finds `Novák` |

```csharp
builder.Services.AddPagination(pagination => pagination
    .AddAspNetCore()
    .UsePostgreSql()
);
```

Your `PaginateConfig<T>` definitions do not change — they stay provider-agnostic, and only the emitted SQL
differs. The switch is **global**: it applies to every config in the process, because the provider is a
property of the database, not of a resource.

**"Follows the column collation" is not the answer here, and PostgreSQL is the engine it is least true of.**
A deterministic collation never case-folds `LIKE`, and before PostgreSQL 18 a nondeterministic one is
rejected by `LIKE` outright (`ERROR: nondeterministic collations are not supported for LIKE`). Measured on
15.19 through the portable strategy, `?filter.name=$ilike:widget` returned **zero** rows against `Widget` and
`WIDGET`. What each leg actually does is tabulated once, under
[`$ilike`](/reference/query-string/#ilike-and-contains-on-a-string-—-contains); the short version is that the
portable path is case-insensitive on SQL Server by collation and on SQLite for ASCII only, and is
case-**sensitive** on PostgreSQL.

### The difference, in SQL

The same request, `?filter.name=$ilike:widget`, against the same config. Without the package:

```sql
SELECT p."Id", p."Name", p."Status", p."Rank"
FROM "Products" AS p
WHERE p."Name" LIKE '%widget%' ESCAPE '\'
```

With `.UsePostgreSql()`:

```sql
SELECT p."Id", p."Name", p."Status", p."Rank"
FROM "Products" AS p
WHERE p."Name" ILIKE '%widget%' ESCAPE '\'
```

One keyword. `$sw:Wid` differs the same way — `ILIKE 'Wid%' ESCAPE '\'` instead of `LIKE`. The pattern, the
escaping and the parameterization are identical; only the operator changes, which is why nothing else about a
config or a query has to know which strategy is registered.

::: warning `$sw` can change cost class with the keyword
`$sw` is the only anchored pattern the engine emits, and therefore the only one a B-tree could ever serve.
PostgreSQL uses a B-tree for `ILIKE` **only if the pattern starts with characters unaffected by case
conversion** ([Index Types, §11.2](https://www.postgresql.org/docs/current/indexes-types.html)) — so
`?filter.name=$sw:Wid`, served as an index range scan under the portable `LIKE` with a `text_pattern_ops`
index or a C-locale database, becomes a sequential scan under `ILIKE`. No query, config, or schema changed:
one package reference and one builder line did.

It is scoped to **alphabetic** prefixes. `$sw` on a digit-leading SKU, order number or phone prefix stays
B-tree eligible under `ILIKE`. Where it does bite, the remedies are a `pg_trgm` GIN or GiST index (which also
serves `$ilike` and `$contains`, neither of which a B-tree ever could), an expression index on `lower(col)`,
or a `citext` column kept on the portable strategy — see *A strategy of your own* below, and the
[performance recipe](/recipes/performance/) for the whole index checklist.
:::

::: info About the SQL on this page
Captured from EF Core's Npgsql provider through `ToQueryString()`, which generates SQL without opening a
connection. That is also how you can check this yourself against your own model. Values are shown inline here
because `ToQueryString()` renders them that way; at run time they are parameters.
:::

Every strategy passes an explicit `ESCAPE '\'`, and the engine escapes `\`, `%`, `_` and `[` in the user's
value, so a search for `100%` matches the literal text rather than everything:

```http
?filter.name=$contains:100%
```

becomes the pattern `%100\%%` — the caller's `%` is escaped into a literal, the surrounding two are the
engine's. A caller therefore cannot smuggle a wildcard through a search box and turn an indexed prefix match
into a full scan. `[` is in the list for SQL Server's sake, where it opens a character range; PostgreSQL
treats `\[` as the literal character, so escaping it costs nothing here. On SQL Server the engine escapes
[a few more characters](/reference/query-string/#search-and-searchby); a query on PostgreSQL does not need them.

Registering the strategy also nudges the OpenAPI examples: with PostgreSQL active, a filterable string field
that allows `ILike` gets `$ilike:…` as its example instead of
[the one it would get otherwise](/integrations/aspnetcore/openapi/).

> `$ilike` without `.UsePostgreSql()` is a plain `LIKE`. The token name describes intent; the guarantee comes
> from the strategy. On SQL Server the common collations are already case-insensitive, so `LIKE` behaves the
> way callers expect — but that is the collation's doing, not the library's.

## Ignoring diacritics <Badge type="tip" text="11.0.2" />

`ILIKE` ignores case but not diacritics: `?search=novak` does not find `Novák`. `NpgsqlLikeStrategies.Unaccent` passes both
sides of the match through PostgreSQL's [`unaccent`](https://www.postgresql.org/docs/current/unaccent.html), and then it
does:

```csharp
using Janzen.Pagination.PostgreSql;

builder.Services.AddPagination(pagination => pagination
    .AddAspNetCore()
    .UseLikeStrategy(NpgsqlLikeStrategies.Unaccent) // instead of UsePostgreSql()
);
```
```sql
WHERE unaccent(p."Name") ILIKE unaccent(@p) ESCAPE '\'
```

It replaces `.UsePostgreSql()`: both set the same strategy, so call one of them. To change a single resource, keep
`.UsePostgreSql()` and put `.WithLikeStrategy(NpgsqlLikeStrategies.Unaccent)` on that configuration.

The database needs the extension. In `OnModelCreating`, followed by a migration:

```csharp
modelBuilder.HasPostgresExtension("unaccent");
```

Without it every pattern match ends in a `500`, with `42883: function unaccent(text) does not exist` in the log.

What to expect of it:

- `search`, `$ilike`, `$sw`, and `$contains` on a string use it. `$eq` and `$in` stay exact, and so does everything over a
  plain `IQueryable` in memory.
- It replaces one character at a time. `muller` finds `Müller`, `mueller` does not.
- A letter with a combining accent matches the same letter written as one character, which `ILIKE` alone
  [tells apart](/reference/query-string/#search-and-searchby).
- A term of nothing but combining accents is empty after `unaccent`, so it matches every row that has a value.
- `unaccent` turns six characters into a wildcard or a backslash, the fullwidth `％` among them. The strategy names them
  to the engine, which escapes them like the wildcards themselves.

### An index for it

PostgreSQL refuses `unaccent` in an index, because the function is not `IMMUTABLE`, so every search reads the whole table.
A function of your own that is can carry one:

```sql
CREATE EXTENSION IF NOT EXISTS pg_trgm;

CREATE FUNCTION f_unaccent(text) RETURNS text
LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE
AS $$ SELECT public.unaccent('public.unaccent', $1) $$;

CREATE INDEX products_name_search ON "Products" USING gin (f_unaccent("Name") gin_trgm_ops);
```

Map it in the model, and hand it to `UnaccentWith`:

```csharp
public static class AppFunctions {
    public static string Unaccent(string text) => throw new NotSupportedException();
}

// OnModelCreating
modelBuilder.HasDbFunction(() => AppFunctions.Unaccent(default!)).HasName("f_unaccent");

// the configuration, or UseLikeStrategy for all of them
.WithLikeStrategy(NpgsqlLikeStrategies.UnaccentWith(text => AppFunctions.Unaccent(text)))
```

Over 200,000 rows on PostgreSQL 18.6, a search for one of them took 0.03 ms with that index and 58 ms without. Every
searchable field needs an index of its own: `search` joins the fields with `OR`, and one without an index brings back the
sequential scan.

Two things to know about the function. `public` is the schema the extension is installed in, so change both if yours is
elsewhere. And `IMMUTABLE` is a promise: after a change to the `unaccent` rules, run `REINDEX`.

## Full-text search <Badge type="tip" text="11.0.2" />

[`SearchableWhere`](/reference/configuration/#searchablewhere) takes any condition the provider translates, so `search` can use
the full-text search of PostgreSQL, here over a `tsvector` column:

```csharp
.SearchableWhere("text", (a, term) =>
    a.SearchVector.Matches(EF.Functions.WebSearchToTsQuery("simple", term))
)
```
```sql
WHERE a."SearchVector" @@ websearch_to_tsquery('simple', @p)
```

A GIN index on the column serves it. What to expect:

- It finds **whole words**, reduced to a stem where the text search configuration has rules for the language. `appl` does not
  find `apple`.
- `websearch_to_tsquery` takes whatever a caller types. `to_tsquery` ends in an error, and so in a `500`, when the text is not
  in its own syntax.
- Leave the [search mode](/reference/configuration/#withsearchmode) at its default. It already asks for every word, and under
  `AllWords` it would get them one at a time, which breaks a phrase in quotes.
- Other searchable fields are joined with `OR`, so one of them without an index of its own brings the sequential scan back.
- The order stays what `sortBy` says. There is no sort by relevance.

## A strategy of your own

You rarely need one: the strategies above cover PostgreSQL. Write your own for a provider with a pattern-match function
of its own, or for a comparison that needs another function or collation. `PaginateLikeStrategy.Create`
<Badge type="tip" text="11.0.2" /> makes one of a single expression over the column and the pattern:

```csharp
using Janzen.Pagination.EntityFrameworkCore.Like;

// The column already holds the text without diacritics, so only the pattern needs unaccent.
var strategy = PaginateLikeStrategy.Create(
    (value, pattern) => EF.Functions.ILike(
        value,
        EF.Functions.Unaccent(pattern),
        PaginateLikeDefaults.EscapeCharacter
    ),
    PaginateFilterOperator.ILike,
    NpgsqlLikeStrategies.Unaccent.WildcardLookalikes
);

builder.Services.AddPagination(p => p.UseLikeStrategy(strategy));
```

The two optional arguments:

- `preferredExampleOperator`: the operator the generated OpenAPI examples show; without one there is no preference.
- `wildcardLookalikes`: the characters your expression turns into `%`, `_`, or `\` after the engine escaped the pattern.
  Name them and the engine escapes them too. Only a function that replaces characters has any, `unaccent` for one; leave
  them out there and a caller can send a live wildcard.

A strategy can also derive from `PaginateLikeStrategyBase`, which takes the `EF.Functions` method to call and passes the
escape character itself, or implement `IPaginateLikeStrategy`.

::: danger Declare the escape character
The pattern you are handed is **already escaped**, with `PaginateLikeDefaults.EscapeCharacter` — a single
backslash. Whatever call you build has to declare that character as its explicit `ESCAPE` argument. Omit it, and the
escape characters stay in the pattern as literal text the data would have to contain: every search for a value
containing `%`, `_`, `[` or `\` — or, on SQL Server, one of
[the characters escaped only there](/reference/query-string/#search-and-searchby) — silently stops matching.
The match set only narrows, never widens — nothing can be smuggled through — but it narrows on every provider
with no default escape character, SQLite and SQL Server among them. PostgreSQL and MySQL take `\` as their
default escape and keep working by accident, which is what makes this easy to ship and not notice.
:::

On SQL Server, `LIKE` follows the collation, so the first choice there is no strategy at all: a collation that ignores case
and accents, set with `UseCollation` on the property. Where the column has to keep its own, the comparison can name
another. The library's tests do not run on SQL Server, so check the result on yours:

```csharp
var strategy = PaginateLikeStrategy.Create((value, pattern) => EF.Functions.Like(
    EF.Functions.Collate(value, "Latin1_General_100_CI_AI_SC"),
    pattern,
    PaginateLikeDefaults.EscapeCharacter
));
```

Call `UseLikeStrategy` once at startup, before serving requests. It sets a static, so the last call wins — do
not switch it per request. To give one resource its own strategy instead, use
[`WithLikeStrategy`](/reference/configuration/#withlikestrategy) on its configuration.

### The static behind it

`UseLikeStrategy(...)` assigns `PaginateLikeDefaults.Strategy`, a public, settable, process-wide property.
Reading it tells you which strategy is active; assigning it is the non-DI way in, for a console tool or a
test host with no service collection:

```csharp
PaginateLikeDefaults.Strategy = NpgsqlLikeStrategies.ILike;
```

It defaults to `PaginateLikeDefaults.Portable`, the library's own portable `LIKE` strategy, so nothing has to
be registered for the engine to work. That property is also how you put the process **back**:

```csharp
PaginateLikeDefaults.Strategy = PaginateLikeDefaults.Portable;   // undo a UsePostgreSql() for this process
```

Because the setter is mutable and shared, a test that swaps it changes behavior for everything running
alongside it — see [Testing your pagination](/recipes/testing/#watch-the-process-wide-statics). Assigning
`null` throws rather than leaving the engine with nothing to call.

## One process, two providers

`UsePostgreSql()` is process-wide, so on its own it makes **every** pattern match emit `ILIKE` — including the
ones aimed at another provider, which rejects the keyword at execution time rather than at startup. The
strategy itself cannot tell the two apart: `BuildLike(value, pattern)` is handed no provider and no context.

The configuration decides instead. `WithLikeStrategy(...)` overrides the process-wide default for one
resource, and is resolved per query:

```csharp
// PostgreSQL stays on native ILIKE via the registration above; this resource is backed by SQL Server.
var invoices = PaginateConfig<Invoice>.Create(b => b
    .WithLimits(25, 100)
    .WithTieBreaker(i => i.Id)
    .WithLikeStrategy(PaginateLikeDefaults.Portable)
    .Filterable("reference", i => i.Reference)
);
```

See [`WithLikeStrategy`](/reference/configuration/#withlikestrategy) for the full rules.

The other route — leave the portable strategy in place everywhere and get case-insensitivity from the column
collation — is **version-bounded on PostgreSQL**. It works on **18.6 or later**: `LIKE` gained support for
nondeterministic collations in 18.0, wildcards included, and 18.6 is the floor because 18.0–18.4 mishandle an
escaped backslash — precisely the byte sequence this engine's escaping produces for a caller value containing
`\`. Upstream's own wording for the 18.6 fix is that `LIKE` treated the escaped backslash "as effectively not
there", which is a pattern that degenerates toward matching everything rather than one that matches nothing.
There is no 18.5: PostgreSQL went 18.4 → 18.6. Wire it from EF Core with `UseCollation` on the property.
On **17 and earlier the route does not exist**: a deterministic collation never folds `LIKE`, and a
nondeterministic one is rejected by it outright — measured on 15.19, 16.15, and 17.11, which all answer
`ERROR: nondeterministic collations are not supported for LIKE` — so the alternatives there are a `citext`
column or a per-provider strategy.

::: danger Do not put a `pg_trgm` index on such a column
On a column with a nondeterministic collation, a GIN or GiST trigram index makes `LIKE` **lose rows without an error**:
the index looks for the letters as they were typed. On 18.6 `LIKE '%novak%'` found `Novák`, `novak`, and `NOVAKOVÁ` with a
sequential scan and one row fewer through the index. PostgreSQL tracks it as
[BUG #20007](https://www.postgresql.org/message-id/20007-9bcd27561e4279bb@postgresql.org), open in December 2026.
:::

Note the asymmetry before reaching for both at once: `ILIKE` does **not** support nondeterministic collations
on any major, so the collation route and `.UsePostgreSql()` are alternatives rather than a combination. That
is measured rather than inferred: 15.19, 16.15, 17.11, and 18.6 all refuse it with SQLSTATE `0A000`, including
the majors where `LIKE` accepts the same column.

## `DateTime` in a `timestamp` column

A `DateTime` filter value is [always UTC](/reference/query-string/#value-formats). That fits
`timestamp with time zone`, the column type Npgsql gives a `DateTime` by default. For a property mapped to
`timestamp without time zone`, Npgsql refuses a UTC value with an exception, so every filter that carries a value ends
in a `500`.

The remedy is a value converter on that property, which drops the UTC mark on the way in and puts it back on the way
out:

```csharp
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

var utcTimestamp = new ValueConverter<DateTime, DateTime>(
    v => DateTime.SpecifyKind(v, DateTimeKind.Unspecified),
    v => DateTime.SpecifyKind(v, DateTimeKind.Utc)
);

modelBuilder.Entity<Reading>().Property(r => r.RecordedAt)
    .HasColumnType("timestamp without time zone")
    .HasConversion(utcTimestamp);

// The same converter serves a nullable property.
modelBuilder.Entity<Reading>().Property(r => r.ArchivedAt)
    .HasColumnType("timestamp without time zone")
    .HasConversion(utcTimestamp);

// A List<DateTime> in one column (timestamp[]) takes it on the element.
modelBuilder.Entity<Reading>().PrimitiveCollection(r => r.Alarms).ElementType(e => e
    .HasStoreType("timestamp without time zone")
    .HasConversion(utcTimestamp)
);
```

`$contains` over the times of related rows (`r => r.Samples.Select(s => s.TakenAt)`) follows the converter on the
related entity's own property.

::: warning The column has to hold UTC
The converter only changes the mark, never the time. A column holding local times is compared as if it held UTC, so a
filter finds the wrong rows, and it is read back marked as UTC. It does not repair such data. Saving works the same
way: a `DateTime` of kind `Local` is written as it stands, so assign UTC values.
:::

Put it only on the properties that need it. The same converter on every `DateTime` of the model, or a parser
registered for `DateTime` through [`PaginateTypeSupport`](../custom-types/) that returns unmarked values, breaks the
`timestamp with time zone` columns, for which Npgsql refuses an unmarked value.

## Testing it

Native `ILIKE` and its `ESCAPE` behavior need a real PostgreSQL server, so no in-process leg can reach them.
The library's own CI runs a PostgreSQL service container for exactly that reason, which is where those
assertions live. Your model, your collations and your indexes are still yours to cover: if you depend on
`UsePostgreSql()`, that seam is worth one integration test of your own — see
[Testing your pagination](/recipes/testing/).
