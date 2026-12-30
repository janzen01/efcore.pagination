# OpenAPI

The same `PaginateConfig` the engine enforces also generates the documented parameters, so the two cannot
drift apart. A field you stop exposing disappears from the document in the same commit it stops working.

```csharp
using Janzen.Pagination.AspNetCore.OpenApi;

builder.Services.AddOpenApi(options =>
    options.AddOperationTransformer<PaginatedQueryOperationTransformer>()
);
```

`PaginatedQueryOperationTransformer` is a plain `IOpenApiOperationTransformer`, so your app keeps ownership of
the document name and the rest of the pipeline.

**Only `Microsoft.AspNetCore.OpenApi` runs it.** Swashbuckle and NSwag generate documents of their own, where a paged
Minimal API endpoint has no parameters at all.

**Reference `Microsoft.AspNetCore.OpenApi` from the app itself**, even though this package already depends on
it. `AddOpenApi()` comes with a source generator that emits interceptors, and the property that allows them,
`InterceptorsNamespaces`, is set by that package's build targets, which only a direct reference imports. With the
package arriving only through `Janzen.Pagination.AspNetCore`, the app fails to build with CS9137.

## Which operations it touches

Only the ones carrying `[PaginatedQuery<TProvider>]` (controllers) or `WithPagination<TProvider>()` (Minimal
APIs). Everything else passes through untouched.

The provider is resolved from DI and, only when nothing is registered, created with
`ActivatorUtilities.CreateInstance` — so **a provider with a parameterless constructor needs no DI
registration**, while a registered one is the instance that gets asked. An instance the transformer activated
itself is disposed once its config has been read.

`GetConfig()` is called **once per provider type per document generation**, not once per operation. The
document itself is not cached: ASP.NET Core rebuilds it on every request to the OpenAPI endpoint, so a
Swagger UI page load, a contract-test run and a monitoring probe each pay for a fresh one. Build the config
once and return the same instance rather than building it inside `GetConfig()`, and reach for ASP.NET Core's
own output caching on the OpenAPI endpoint if the cost shows up.

Before adding anything, the transformer **removes the parameters the framework generated for
`PaginateQuery`** — any query parameter whose name matches one of the six, or begins with `filter.`. Without
that step the document would carry both the framework's guess (`SortBy`, `Filters`, …) and the real contract. It also
removes the request body an `[ApiController]` infers for a `PaginateQuery` without `[FromQuery]`, because the
[binder reads the query string](../#paginatequery-always-binds-from-the-query-string) either way.

## What it emits

Six parameters plus a `400`, in this order:

| Parameter | Shape | Built from |
|-----------|-------|------------|
| `page` | `integer`, minimum `1`, default `1` | `WithMaxOffset` |
| `limit` | `integer`, minimum `1`, **maximum `MaxLimit`**, default `DefaultLimit` — or a `oneOf` of that range and `-1` where the resource called `AllowUnlimited` | `WithLimits`, `AllowUnlimited` |
| `sortBy` | `array` of `string`, exploded, **enum of every `field:ASC` / `field:DESC`**, maximum `MaxSortFields` items | `Sortable`, `DefaultSortBy`, `WithGuards` |
| `search` | `string`, maximum `MaxSearchLength` characters | `Searchable`, `SearchableValue`, `SearchableWhere`, `WithGuards`, `WithSearchMode` |
| `searchBy` | `array` of `string`, exploded, enum of the searchable names | the same three declarations |
| `filter.<field>` | `array` of `string`, exploded, one parameter **per filterable field** | `Filterable`, `FilterableMany`, `FilterableWhere`, `WithGuards` |
| `400` response | `application/problem+json` with `type` / `title` / `status` / `detail` / `code`, plus `traceId` where the app sends one | fixed |

Four conditions worth knowing:

- **Both search parameters are omitted** when the config declares no searchable field at all. There is no
  free-text surface to document: `search` would advertise an input whose only possible answer is a `400`, and
  `searchBy` one with nothing to narrow.
- **`searchBy` alone is omitted** when the config calls
  [`IgnoreSearchByInQueryParam()`](/reference/configuration/#ignoresearchbyinqueryparam). It is ignored at
  run time, so advertising it would be a lie.
- **`filter.` parameters are ordered by field name** (ordinal), not by declaration order, so the document is
  stable across config edits that only move lines around.
- **Three descriptions grow a sentence** when the matching guard is configured, which is why the `page`,
  `limit` and `search` rows above name a builder method rather than saying "fixed": `page` under
  [`WithMaxOffset`](/reference/configuration/#withmaxoffset), `limit` under
  [`AllowUnlimited`](/reference/configuration/#allowunlimited), and `search` under
  [`WithMinSearchLength`](/reference/configuration/#withminsearchlength) above 1 and where it is
  [read word by word](/reference/configuration/#withsearchmode). An unguarded resource says
  nothing extra, so adding one of those calls shows up as a description diff in a committed artifact.

A field declared with [`WholeDays`](/reference/configuration/#wholedays) says that a date without a time stands for the
whole day, in "the time zone this resource uses". It does not name the zone, because a configuration may take the zone from the
user and the document would then differ with whoever asked for it. The name is in
[the metadata](/reference/configuration/#reading-the-configuration-back) if you want to publish it.

The `limit` schema only grows a `oneOf` on a resource that called
[`AllowUnlimited`](/reference/configuration/#allowunlimited), and it is the whole reason it grows one: the
description advertises `-1` and a flat `minimum: 1` beside it is a contradiction a gateway acts on. Everywhere
else the parameter keeps the single range it always had, because `-1` really is a `400` there.

All eleven [guards](/reference/configuration/#guards) reach the document. Five of them are expressible as
JSON Schema and are published that way — `MaxLimit` as `maximum`, `MaxSortFields` as `maxItems` and
`MaxSearchLength` as `maxLength`, alongside `DefaultLimit` as the `default` and `UnlimitedMaxRows` as the
`-1` branch of the `oneOf` above. The rest have no keyword that fits and are published as a sentence
instead: `MaxOffset` on `page`, `MinSearchLength` and `MaxSearchWords` on `search`, `MaxFilterValues` /
`MaxFilterConditions` on every `filter.<field>`, and `ContainsLimit` on a collection field that grants `$contains`. The `page` minimum is not on either list: it is a hard 1
the engine does not let a resource move, so there is no guard behind it to publish. A validating gateway therefore turns away
at the edge only what the engine already answers with a `400` — with one caveat: the engine measures the
**trimmed** search term, so a padded one can be inside `MaxSearchLength` for the engine and outside
`maxLength` for the validator.

The `400` schema documents **what that operation actually sends**, which is why it is not the same on both
legs. `type`, `title`, `status`, `detail`, and `code` are always there — `code` names the cause as a stable
token, so a client branches on it rather than on the `detail` prose; see
[Errors as ProblemDetails](../#errors-as-problemdetails) for the member itself. `traceId` is added by the app's
`ProblemDetailsFactory` on a controller operation and by the problem-details writer on a Minimal API one, so
it is published for every controller operation and for a Minimal API operation only when the app registered
`AddProblemDetails()` — see [Errors as ProblemDetails](../#errors-as-problemdetails). `instance` is not
published at all: neither pipeline sets one and the framework synthesizes none, so a generated model would
carry a property that is always `null`.

An operation that already declares a `400` of its own — `ProducesProblem(400)`, `[ProducesResponseType(400)]`
— keeps it untouched: the pagination `400` is added only where the operation has none, so the two never end up
side by side on one operation.

**The response envelope** is completed as well, on an operation whose success type is `PaginatedResponse<T>`. The
framework marks only constructor parameters as `required`, so `hasNextPage` and the request echo would be optional in a
generated client although they are always sent; every member of `meta` and `links` is `required` instead. The counters are
plain `integer`, where the web defaults publish `integer | string` for a number a client may *send* as a string. A host
whose JSON options leave out nulls or write numbers as strings keeps the looser schema, because there it is the true one.

Exploded array parameters are what tell a client to repeat the key — `?sortBy=a:ASC&sortBy=b:DESC` — rather
than comma-join it.

## What a reader actually sees

Take the config from the [guide](/guide/configuration/#where-a-config-lives), with `price` added as a
filterable decimal and `status` as an enum:

**`limit`** carries the resource's real numbers, not placeholders:

> Number of records per page. Must be between 1 and 100; out-of-range values return 400. Defaults to 25 when
> omitted.

**`sortBy`** lists the fields with their documented types, and its schema default is your `DefaultSortBy`:

> Parameter to sort by. Repeat this parameter to sort by multiple fields. The URL order defines sort priority.
>
> Sortable fields:
>
> - `name` (`string`)
> - `price` (`number`)

```json
"enum": ["name:ASC", "name:DESC", "price:ASC", "price:DESC"],
"default": ["name:ASC"]
```

A field whose [null order](/reference/configuration/#null-order) the config sets says so: `` `lastVisit` (`date-time`, nulls last) ``.
In the list of `searchBy`, a field [found by its whole value](/reference/configuration/#searchablevalue) does:
`` `number` (`integer`, whole value) ``.

**`filter.status`** spells out the grammar and the operators *that field* allows:

> Filter by `status`.
>
> Value type: `Draft | Active | Discontinued`
>
> Format: `filter.status=[$not:][$and:|$or:]$OPERATION[:VALUE[,VALUE...]]`
>
> At most 100 comma-separated values in one criterion, and at most 20 filter criteria across the whole
> request; beyond either the request returns 400.
>
> Available operations:
>
> - `$eq`
> - `$in`
>
> Modifiers, available on every field:
>
> - `$not`
> - `$and`
> - `$or`

An enum field documents its members as the value type, which is how a caller learns that enums are matched
**by name** — the name a response carries, where `[JsonStringEnumMemberName]` gives a member one. The grammar line is the one the
[query-string reference](/reference/query-string/#grammar) publishes, down to the brackets: everything in it
is optional except the operator, which is why `$null` — an operator that takes no value — is a legal
criterion on its own. `$not`, `$and` and `$or` are listed separately because they are modifiers rather than
operators, and are available on every field whatever its operator set.

## Types and examples

The CLR type of the selector decides both the documented type name and the generated example value:

| Selector type | Documented as | Example |
|---------------|---------------|---------|
| `string` | `string` | `text` |
| `Guid` | `uuid` | `00000000-0000-0000-0000-000000000000` |
| `bool` | `boolean` | `true` |
| `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong` | `integer` | `42` |
| `float`, `double`, `decimal` | `number` | `9.99` |
| `DateTime`, `DateTimeOffset` | `date-time` | `2025-01-01T00:00:00Z` |
| `DateOnly` | `date` | `2025-01-01` |
| `TimeOnly` | `time` | `09:00:00` |
| `TimeSpan` | `duration` | `PT2H30M` |
| `char` | `character` | `a` |
| an enum | its members, joined by a pipe | the first member |
| `Instant` ([NodaTime](../../nodatime/)) | `date-time (UTC)` | `2025-01-01T00:00:00Z` |
| `LocalDate` ([NodaTime](../../nodatime/)) | `date` | `2025-01-01` |
| `LocalDateTime` ([NodaTime](../../nodatime/)) | `date-time (local)` | `2025-01-01T00:00:00` |
| `LocalTime` ([NodaTime](../../nodatime/)) | `time` | `09:00:00` |
| `OffsetDateTime` ([NodaTime](../../nodatime/)) | `date-time (offset)` | `2025-01-01T00:00:00-05:00` |
| `Duration` ([NodaTime](../../nodatime/)) | `duration` | `PT2H30M` |
| `YearMonth` ([NodaTime](../../nodatime/)) | `year-month` | `2025-01` |
| anything else (a type you registered yourself) | the type's name | `value` |

Nullable types document as their underlying type. A duration is exemplified in its ISO-8601 spelling and an
offset date-time with a negative offset, because both forms survive being pasted into a URL unencoded: a
literal `+` decodes to a space.

The example's **operator** is `$eq` wherever the field grants it, and otherwise the lowest operator it does
grant, `$null` last of all — except that when a [LIKE strategy](../../postgresql/) advertises a preferred
operator and the field allows it, that one wins. So the same config documents `$eq:text` normally and
`$ilike:text` once `UsePostgreSql()` is registered: the example follows what the deployment can actually do.
The rule is deliberately independent of the order the operators were declared in, because this example lands
in a consumer's committed OpenAPI document and a regenerated one is diffed against it.

Two operators are not spelled `$operator:value`, because the engine does not accept them that way. `$null`
carries no value and is exemplified bare; `$btw` takes exactly two comma-separated bounds and is exemplified
with both.

## Descriptions <Badge type="tip" text="11.0.2" />

[`Describe`](/reference/configuration/#describe) says what a field means. On a filter the text is a paragraph under its name,
where Markdown is rendered; a sortable or searchable field gets it in its bullet, on one line:

```csharp
.Sortable("rank", p => p.Rank).Describe("Position in the catalog, 1 is the first.")
```

> - `rank` (`integer`): Position in the catalog, 1 is the first.

A filter declared with [`FilterableWhere`](/reference/configuration/#filterablewhere) is worth describing always: the document
can only say that it takes `$eq`.

## Badges

[`ShowBadge`](/reference/configuration/#showbadge) appends an inline `<code>` chip to the description of the
parameter — or, for a sortable or searchable field, to that field's bullet in the list:

```csharp
.Filterable("isHidden", a => a.IsHidden, PaginateFilterOperator.Eq)
    .When(currentUserIsAdmin).ShowBadge("Admin only", "language-admin")
```

renders as `Filter by isHidden. <code class="language-admin">Admin only</code>`, which you color from the
reference UI's own custom CSS:

```css
.language-admin { background: #8B1A1A; color: #fff; border-radius: 4px; padding: 1px 6px }
```

The class is emitted verbatim; the library does not validate it, because which classes survive is the
renderer's rule. The `language-` prefix above is Scalar's: it renders descriptions as GitHub-flavored Markdown
through a sanitizer that strips inline `style` and every class on a `<code>` element except one matching
`language-*`, so a badge styled any other way arrives there as plain text. Another UI may keep different
classes, or none. Badge names and classes are HTML-encoded, so a stray `<` cannot break the markup.

Coloring is limited to descriptions. The `sortBy` and `searchBy` **enum values** are plain strings in the
schema, so a badge cannot reach them — a sortable field's badge shows in the field list above the enum, not
on the entry itself.

## Conditional fields stay documented

A field gated by [`.When(false)`](/reference/configuration/#when) is still emitted. The document therefore
describes the **widest** contract rather than the current caller's, and enforcement happens at query time —
where the rejection is deliberately indistinguishable from an unknown field.

That asymmetry is the reason `.When(...)` insists on a badge: the parameter is visible to everyone, so the
restriction has to be visible too.

## An operator list a program can read <Badge type="tip" text="11.0.2" />

The descriptions are for people. A client that builds its filter controls from the document needs the operators and the values
of an enum as data, so that nobody copies them by hand. An operation transformer of your own adds them, with public members
only:

```csharp
public sealed class FilterMetadataTransformer : IOpenApiOperationTransformer {

    private readonly static JsonSerializerOptions EnumNames = new() {
        Converters = { new JsonStringEnumConverter() },
    };

    public Task TransformAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken
    ) {

        var attribute = context.Description.ActionDescriptor.EndpointMetadata
            .OfType<PaginatedQueryAttribute>()
            .FirstOrDefault();
        if (attribute is null) return Task.CompletedTask;

        var provider = (IPaginateConfigProvider)ActivatorUtilities.GetServiceOrCreateInstance(
            context.ApplicationServices,
            attribute.ConfigProviderType
        );

        foreach (var field in provider.GetConfig().FilterableFields) {

            var parameter = operation.Parameters?.OfType<OpenApiParameter>()
                .FirstOrDefault(candidate => candidate.Name == $"filter.{field.Name}");
            if (parameter is null) continue;

            var type = Nullable.GetUnderlyingType(field.Type) ?? field.Type;
            var operators = field.Operators.Order().Select(PaginateFilterOperators.GetToken);
            var metadata = new JsonObject {
                ["type"] = type.IsEnum ? "enum" : type.Name,
                ["operators"] = JsonSerializer.SerializeToNode(operators),
            };
            if (type.IsEnum) {
                metadata["values"] = JsonSerializer.SerializeToNode(Enum.GetValues(type), EnumNames);
            }

            parameter.Extensions ??= new Dictionary<string, IOpenApiExtension>();
            parameter.Extensions["x-paginate"] = new JsonNodeExtension(metadata);

        }

        return Task.CompletedTask;

    }

}
```

Register it **after** the library's own, because it looks for the parameters that one adds:

```csharp
builder.Services.AddOpenApi(options => options
    .AddOperationTransformer<PaginatedQueryOperationTransformer>()
    .AddOperationTransformer<FilterMetadataTransformer>()
);
```

`filter.status` then carries

```json
"x-paginate": { "type": "enum", "operators": ["$eq", "$in"], "values": ["Draft", "Active", "Discontinued"] }
```

An `x-` member is an extension, so a client generator ignores it unless you teach it otherwise: read it in a small step of your
own, or serve the same data from [an endpoint](/recipes/#expose-the-contract-as-metadata).
