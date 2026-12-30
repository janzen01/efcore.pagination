# Janzen.Pagination.PostgreSql

PostgreSQL provider for [Janzen.Pagination](https://github.com/janzen01/efcore.pagination) —
case-insensitive search via PostgreSQL's native **`ILIKE`** operator.

Without a provider package the engine falls back to a portable `LIKE`, whose case-sensitivity is
whatever the engine underneath it does — and on PostgreSQL that is **case-sensitive**, with no
column collation that changes it before 18.6. This package registers a strategy that emits true
`ILIKE`, giving correct case-insensitive search on PostgreSQL on every supported major.

## Install

```bash
dotnet add package Janzen.Pagination.PostgreSql
```

This is the `11.x` line, targeting .NET 11 and EF Core 11. The `10.x` line, for .NET 10, is serviced in
parallel; its documentation is [its own copy](https://janzen01.github.io/efcore.pagination/v10.1.x/).

Requires [`Janzen.Pagination.EntityFrameworkCore`](https://www.nuget.org/packages/Janzen.Pagination.EntityFrameworkCore)
(referenced transitively).

## Usage

Register once at startup. It makes **every** `PaginateConfig` emit native `ILIKE` in place of the portable
`LIKE`, except one that names a strategy of its own with
[`WithLikeStrategy`](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/configuration/#withlikestrategy):

```csharp
// Program.cs
builder.Services.AddPagination(pagination => pagination
    .AddAspNetCore()   // optional: ASP.NET Core integration
    .UsePostgreSql() // emit native ILIKE for case-insensitive search / pattern filtering
);
```

Your `PaginateConfig<T>` definitions stay provider-agnostic:

```csharp
PaginateConfig<Product>.Create(b => b
    .WithLimits(25, 100)
    .Sortable("name", p => p.Name)
    .Searchable("name", p => p.Name)
    .WithTieBreaker(p => p.Id)
);
```

## What it changes

Three things emit a pattern match: free-text `search`, the [`$ilike` and `$sw` filter
operators](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/query-string/#operator-reference), and
`$contains` on a string field. This package makes all of them use [`ILIKE` instead of
`LIKE`](https://janzen01.github.io/efcore.pagination/v11.0.x/integrations/postgresql/#like-vs-ilike). Both forms pass an
explicit `ESCAPE '\'`, and the engine escapes `\`, `%`, `_` and `[` in the user's value (and, on SQL Server, the
characters a code page can turn into one of them), so a search for `100%` matches that literal text.

It also nudges the generated OpenAPI examples: a filterable string field that allows `ILike` gets `$ilike:…`
as its example operator.

## Ignoring diacritics

`ILIKE` ignores case but not diacritics. To find `Novák` by `novak` as well, register the strategy that uses PostgreSQL's
`unaccent` extension in place of `UsePostgreSql()`:

```csharp
builder.Services.AddPagination(pagination => pagination
    .AddAspNetCore()
    .UseLikeStrategy(NpgsqlLikeStrategies.Unaccent)
);
```

`WithLikeStrategy(NpgsqlLikeStrategies.Unaccent)` does the same for one configuration. The extension has to be installed in the
database, and a large table wants an index over a function of your own; [Ignoring
diacritics](https://janzen01.github.io/efcore.pagination/v11.0.x/integrations/postgresql/#ignoring-diacritics) has both.

## Documentation

- [PostgreSQL integration](https://janzen01.github.io/efcore.pagination/v11.0.x/integrations/postgresql/)
- [Query-string contract](https://janzen01.github.io/efcore.pagination/v11.0.x/reference/query-string/)
- [Full guide](https://janzen01.github.io/efcore.pagination/v11.0.x/)

## Debugging

The package ships **embedded PDBs with Source Link**, so a debugger steps straight into these sources at the exact
commit the version was built from. Nothing to configure: no symbol server, no separate symbol download, and it works
offline.

## License

[MIT](https://github.com/janzen01/efcore.pagination/blob/master/LICENSE) © Lubos Jansky
