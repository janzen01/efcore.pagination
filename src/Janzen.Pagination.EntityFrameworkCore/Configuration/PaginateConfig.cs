using Janzen.Pagination.EntityFrameworkCore.Engine;
using Janzen.Pagination.EntityFrameworkCore.Like;
using Janzen.Pagination.EntityFrameworkCore.Model;

using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace Janzen.Pagination.EntityFrameworkCore.Configuration;

/// <summary>
///     The entity-agnostic, read-only view of a <see cref="PaginateConfig{TEntity}" />: the page-size limits, the DoS
///     guards, the default sort, the field metadata and the <c>searchBy</c> opt-out. The ASP.NET Core OpenAPI
///     transformer reads a config through this interface, and it is equally available to you — via
///     <see cref="IPaginateConfigProvider.GetConfig" /> — for a <c>/meta</c> endpoint, an admin UI, or a contract test.
///     Immutable, so a config is safe to hold in a static field.
/// </summary>
public interface IPaginateConfig {

	/// <summary>
	///     Page size applied when the request omits <c>limit</c>. Set by
	///     <see cref="PaginateConfigBuilder{TEntity}.WithLimits" />.
	/// </summary>
	int DefaultLimit { get; }

	/// <summary>
	///     Upper bound on the request's <c>limit</c>; a larger value is rejected with a 400, never clamped. Set by
	///     <see cref="PaginateConfigBuilder{TEntity}.WithLimits" />, which is required — there is no implicit page size.
	/// </summary>
	int MaxLimit { get; }

	/// <summary>
	///     Maximum number of comma-separated values in one filter list — <c>$in</c>, <c>$btw</c> and <c>$contains</c> on
	///     a collection field. Counted per criterion, so it bounds one list rather than the request; a longer list is a
	///     400. <see cref="ContainsLimit" /> says how <c>$contains</c> on a collection is counted, which by default is
	///     over the whole request, and the days of <c>$in</c> on a field declared with
	///     <see cref="PaginateConfigBuilder{TEntity}.WholeDays(TimeZoneInfo)" /> always are. Defaults to 100, set by
	///     <see cref="PaginateConfigBuilder{TEntity}.WithGuards" />.
	/// </summary>
	int MaxFilterValues { get; }

	/// <summary>
	///     How the values of <c>$contains</c> on a collection field are counted against <see cref="MaxFilterValues" />:
	///     over the whole request, which is the default, in each criterion alone, or not at all. Set by
	///     <see cref="PaginateConfigBuilder{TEntity}.WithContainsLimit" />.
	/// </summary>
	/// <remarks>A default interface member so an existing external implementation of this interface keeps compiling.</remarks>
	PaginateContainsLimit ContainsLimit => PaginateContainsLimit.PerRequest;

	/// <summary>
	///     Maximum number of filter criteria in one request, counted across every <c>filter.&lt;field&gt;</c> value of
	///     every field — 20 in total by default, not 20 per field. Exceeding it is a 400. Set by
	///     <see cref="PaginateConfigBuilder{TEntity}.WithGuards" />.
	/// </summary>
	int MaxFilterConditions { get; }

	/// <summary>
	///     The maximum number of <c>sortBy</c> values one request may send; more is a 400. Only request-supplied sorts count
	///     — <see cref="DefaultSortBy" /> entries and the configured tie-breaker are not measured against it. Defaults
	///     to 5, set by <see cref="PaginateConfigBuilder{TEntity}.WithGuards" />.
	/// </summary>
	int MaxSortFields { get; }

	/// <summary>
	///     Maximum number of characters in the <c>search</c> term, and in a <c>$ilike</c> / <c>$sw</c> /
	///     <c>$contains</c> pattern on a string field; a longer value is a 400 before the query runs. Defaults to
	///     256, set by <see cref="PaginateConfigBuilder{TEntity}.WithGuards" />.
	/// </summary>
	int MaxSearchLength { get; }

	/// <summary>
	///     Minimum number of characters in the <c>search</c> term, measured after trimming, and in a <c>$ilike</c> /
	///     <c>$sw</c> / <c>$contains</c> pattern on a string field, measured as sent; a shorter value is a 400
	///     before the query runs. Under <see cref="PaginateSearchMode.AllWords" /> the longest word of the term is
	///     measured. Defaults to 1 — any non-blank term runs, and an empty pattern never does. Set by
	///     <see cref="PaginateConfigBuilder{TEntity}.WithMinSearchLength" />.
	/// </summary>
	/// <remarks>A default interface member so an existing external implementation of this interface keeps compiling.</remarks>
	int MinSearchLength => 1;

	/// <summary>
	///     How the <c>search</c> term is read: as one piece of text, which is the default, or as words that all have to be
	///     found. Set by <see cref="PaginateConfigBuilder{TEntity}.WithSearchMode" />.
	/// </summary>
	/// <remarks>A default interface member so an existing external implementation of this interface keeps compiling.</remarks>
	PaginateSearchMode SearchMode => PaginateSearchMode.Phrase;

	/// <summary>
	///     Maximum number of words in the <c>search</c> term, a repeated one included; more is a 400. It applies only while
	///     <see cref="SearchMode" /> is <see cref="PaginateSearchMode.AllWords" />. Defaults to 8, set by
	///     <see cref="PaginateConfigBuilder{TEntity}.WithSearchMode" />.
	/// </summary>
	/// <remarks>A default interface member so an existing external implementation of this interface keeps compiling.</remarks>
	int MaxSearchWords => 8;

	/// <summary>
	///     Maximum number of rows a request may skip — <c>(page - 1) × limit</c> — or <see langword="null" /> for no
	///     ceiling, which is the default. A deeper page is a 400 raised before the count query. Set by
	///     <see cref="PaginateConfigBuilder{TEntity}.WithMaxOffset" />.
	/// </summary>
	/// <remarks>A default interface member so an existing external implementation of this interface keeps compiling.</remarks>
	int? MaxOffset => null;

	/// <summary>
	///     Row ceiling for <c>limit=-1</c>, or <see langword="null" /> when this resource does not accept it — the
	///     default. Set by <see cref="PaginateConfigBuilder{TEntity}.AllowUnlimited" />.
	/// </summary>
	/// <remarks>A default interface member so an existing external implementation of this interface keeps compiling.</remarks>
	int? UnlimitedMaxRows => null;

	/// <summary>
	///     Sorts applied, in declaration order, when the request sends no <c>sortBy</c> — empty when none was declared.
	///     A request that does send <c>sortBy</c> replaces these entirely; they never merge. Each field must also be
	///     declared sortable or <see cref="PaginateConfig{TEntity}.Create(System.Action{PaginateConfigBuilder{TEntity}})" /> throws, and an entry disabled by
	///     <see cref="PaginateConfigBuilder{TEntity}.When" /> is skipped rather than fatal. The configured tie-breaker
	///     is appended last either way.
	/// </summary>
	IReadOnlyList<PaginateSort> DefaultSortBy { get; }

	/// <summary>
	///     Metadata for every declared sortable field — public name, the selector's CLR type and optional
	///     <see cref="PaginateBadge" />. The ASP.NET Core OpenAPI transformer turns it into the <c>sortBy</c> enum
	///     (<c>name:ASC</c> / <c>name:DESC</c>). This is the documented surface, so a field disabled by
	///     <see cref="PaginateConfigBuilder{TEntity}.When" /> is still listed.
	/// </summary>
	IReadOnlyList<PaginateFieldMetadata> SortableFields { get; }

	/// <summary>
	///     Metadata for every declared searchable field — public name, the type of its value, and optional
	///     <see cref="PaginateBadge" />. The type is <c>string</c> except on a field declared with
	///     <see cref="PaginateConfigBuilder{TEntity}.SearchableValue{TValue}" />. The ASP.NET Core OpenAPI transformer turns it into the <c>searchBy</c> enum,
	///     which it omits entirely when <see cref="IgnoreSearchByInQueryParam" /> is set. A field disabled by
	///     <see cref="PaginateConfigBuilder{TEntity}.When" /> is still listed.
	/// </summary>
	IReadOnlyList<PaginateFieldMetadata> SearchableFields { get; }

	/// <summary>
	///     Metadata for every declared filterable field — public name, the value's CLR type (a nullable type is
	///     reported as its underlying type), the whitelisted <see cref="PaginateFilterOperator" /> set and optional
	///     <see cref="PaginateBadge" />. The ASP.NET Core OpenAPI transformer emits one <c>filter.&lt;name&gt;</c>
	///     query parameter per entry, listing that field's operator tokens plus the <c>$not</c> / <c>$and</c> /
	///     <c>$or</c> prefixes. A field disabled by <see cref="PaginateConfigBuilder{TEntity}.When" /> is still listed.
	/// </summary>
	IReadOnlyList<PaginateFilterFieldMetadata> FilterableFields { get; }

	/// <summary>
	///     Drops the <c>searchBy</c> query parameter from the contract: <c>search</c> then spans every searchable field
	///     enabled for this caller, a supplied <c>searchBy</c> is neither applied nor validated, <c>meta.searchBy</c>
	///     stays empty, and the ASP.NET Core OpenAPI transformer stops advertising the parameter. Set by
	///     <see cref="PaginateConfigBuilder{TEntity}.IgnoreSearchByInQueryParam" />.
	/// </summary>
	bool IgnoreSearchByInQueryParam { get; }

	/// <summary>
	///     The pattern-match strategy this configuration uses, or <see langword="null" /> — the default — to follow
	///     <see cref="PaginateLikeDefaults.Strategy" />. Set by
	///     <see cref="PaginateConfigBuilder{TEntity}.WithLikeStrategy" />, which is what lets one process serve two
	///     database providers.
	/// </summary>
	/// <remarks>A default interface member so an existing external implementation of this interface keeps compiling.</remarks>
	IPaginateLikeStrategy? LikeStrategy => null;

}

/// <summary>
///     Entity-agnostic provider of a resource's pagination configuration. It exists because the ASP.NET Core OpenAPI
///     transformer only has the provider's <c>Type</c> — from <c>[PaginatedQuery&lt;TProvider&gt;]</c> or
///     <c>WithPagination&lt;TProvider&gt;()</c>, both constrained to this interface — so it cannot name the entity and
///     reads the configuration as <see cref="IPaginateConfig" /> metadata. Consumers implement
///     <see cref="IPaginateConfigProvider{TEntity}" />, which fulfils this one.
/// </summary>
public interface IPaginateConfigProvider {

	/// <summary>
	///     Exposes the resource's limits and sortable / searchable / filterable field metadata without naming the
	///     entity. The OpenAPI transformer resolves the provider type from the container first and activates it through
	///     <c>ActivatorUtilities</c> only when nothing is registered, so a provider with a parameterless constructor
	///     still needs no registration. It is called once per provider type per document generation, and an instance
	///     the transformer activated itself is disposed once it has been.
	/// </summary>
	IPaginateConfig GetConfig();

}

/// <summary>
///     The entity-typed provider a consumer implements: it names the entity, so the configuration comes back as
///     <see cref="PaginateConfig{TEntity}" />. This is how the ASP.NET Core integration finds a config to document; it
///     is optional for querying, which takes the config directly. Implement only the typed <c>GetConfig()</c> — the
///     non-generic <see cref="IPaginateConfigProvider" /> member is provided over it. Name the implementing type in
///     <c>[PaginatedQuery&lt;TProvider&gt;]</c> (controllers) or <c>WithPagination&lt;TProvider&gt;()</c> (Minimal
///     APIs) and the registered operation transformer documents the resource's parameters.
/// </summary>
public interface IPaginateConfigProvider<TEntity> : IPaginateConfigProvider {

	/// <summary>
	///     Supplies the resource's <see cref="PaginateConfig{TEntity}" /> — the one member an implementer writes. Its
	///     return value is what the ASP.NET Core OpenAPI integration documents; querying does not go through it, since
	///     the entry points take a config directly.
	/// </summary>
	/// <remarks>
	///     Building a config validates the declared fields and freezes three dictionaries, so build it once and return
	///     the same instance — a static field or a DI singleton. Rebuilding per request works but is wasted allocation;
	///     the exception is per-user gating with <see cref="PaginateConfigBuilder{TEntity}.When" />, where one cached
	///     config per role is the affordable route. Take that exception seriously when the condition is an authorization
	///     outcome: every caller shares a single cached instance, so the first caller to build it decides which
	///     fields everyone else may sort, search, and filter on. Key the cache by whatever the condition reads, or
	///     build per request — never cache one config across callers the condition can tell apart. The same goes for a
	///     time zone given to <see cref="PaginateConfigBuilder{TEntity}.WholeDays(TimeZoneInfo)" /> that depends on the caller.
	/// </remarks>
	new PaginateConfig<TEntity> GetConfig();

	/// <summary>
	///     Fulfils the non-generic <see cref="IPaginateConfigProvider.GetConfig" /> by delegating to the typed overload,
	///     so implementers only write the typed <c>GetConfig()</c> — the base member is provided for free. The <c>new</c>
	///     typed member hides the base one in this scope, so this delegates to the implementer's method, not itself.
	/// </summary>
	IPaginateConfig IPaginateConfigProvider.GetConfig() => GetConfig();

}

/// <summary>
///     One sort entry: a <paramref name="Field" /> name and the <paramref name="Direction" /> to order it in.
///     <see cref="IPaginateConfig.DefaultSortBy" /> is a list of these, added via
///     <see cref="PaginateConfigBuilder{TEntity}.DefaultSortBy" /> and applied in that order when the request carries
///     no <c>sortBy</c>. A default sort field must also be sortable —
///     <see cref="PaginateConfig{TEntity}.Create(System.Action{PaginateConfigBuilder{TEntity}})" /> throws otherwise — and one disabled by <c>When(false)</c> is
///     skipped rather than failing the query.
/// </summary>
/// <param name="Field">Name of a field that must also be declared <c>Sortable</c>.</param>
/// <param name="Direction">Ascending or descending.</param>
public sealed record PaginateSort(string Field, PaginateSortDirection Direction);

/// <summary>
///     An optional presentation badge attached to a field: a <paramref name="Name" /> label and an optional
///     <paramref name="CssClass" />. Surfaced in the OpenAPI metadata and rendered as a chip by the API reference UI;
///     the class is how you color it, via the renderer's custom CSS. It is passed through verbatim; which classes a
///     given renderer keeps is the renderer's rule (see <see cref="PaginateConfigBuilder{TEntity}.ShowBadge" />).
/// </summary>
/// <param name="Name">The chip's label text.</param>
/// <param name="CssClass">Optional CSS class to color the chip, emitted verbatim; <see langword="null" /> gives a neutral chip.</param>
public sealed record PaginateBadge(string Name, string? CssClass);

/// <summary>
///     Read-only view of one declared sortable or searchable field, as listed by
///     <see cref="IPaginateConfig.SortableFields" /> and <see cref="IPaginateConfig.SearchableFields" />:
///     <paramref name="Name" /> is the field name as used in <c>sortBy</c> or <c>searchBy</c>,
///     <paramref name="Type" /> the type of the field's value — <c>typeof(string)</c> on a searchable field unless
///     <c>SearchableValue</c> declared it —
///     and <paramref name="Badge" /> the optional <see cref="PaginateBadge" />. Use when documenting or introspecting
///     a config yourself, the way the OpenAPI transformer does. Conditional fields are listed whatever their
///     <c>When(...)</c> condition.
/// </summary>
/// <param name="Name">The field name as used in <c>sortBy</c> or <c>searchBy</c>. Matched case-insensitively.</param>
/// <param name="Type">The type of the field's value; <c>typeof(string)</c> for a searchable field unless <c>SearchableValue</c> declared it.</param>
/// <param name="Badge">Optional presentation chip for the generated docs, or <see langword="null" />.</param>
public sealed record PaginateFieldMetadata(string Name, Type Type, PaginateBadge? Badge = null) {

	/// <summary>
	///     Where a sort by this field puts null values, with the configuration's default already applied.
	///     <see cref="PaginateNullOrder.ProviderDefault" /> when nothing sets it, when only a default does and the field cannot
	///     be null, and on a searchable field.
	/// </summary>
	public PaginateNullOrder NullOrder { get; init; }

	/// <summary>What the field means, as given to <see cref="PaginateConfigBuilder{TEntity}.Describe" />, or <see langword="null" />.</summary>
	public string? Description { get; init; }

}

/// <summary>
///     Read-only view of one declared filterable field, as listed by <see cref="IPaginateConfig.FilterableFields" />:
///     <paramref name="Name" /> is the token in <c>filter.&lt;name&gt;=$op:value</c>, <paramref name="Type" /> the
///     filtered value's type (a nullable column reports its underlying type), <paramref name="Operators" /> the
///     allowlist of <see cref="PaginateFilterOperator" /> values granted for it — any other operator is a 400 — and
///     <paramref name="Badge" /> the optional <see cref="PaginateBadge" />. Use when documenting or introspecting a
///     config yourself, the way the OpenAPI transformer does. Conditional fields are listed whatever their
///     <c>When(...)</c> condition.
/// </summary>
/// <param name="Name">The field token in <c>filter.&lt;name&gt;=$op:value</c>. Matched case-insensitively.</param>
/// <param name="Type">The filtered value's type; a nullable column reports its <b>underlying</b> type (<c>int?</c> is reported as <c>int</c>).</param>
/// <param name="Operators">The operators granted for this field — any other operator in a request is a 400.</param>
/// <param name="Badge">Optional presentation chip for the generated docs, or <see langword="null" />.</param>
public sealed record PaginateFilterFieldMetadata(string Name, Type Type, IReadOnlySet<PaginateFilterOperator> Operators, PaginateBadge? Badge = null) {

	/// <summary>
	///     The time zone whose whole day a date without a time stands for on this field, or <see langword="null" /> when
	///     <see cref="PaginateConfigBuilder{TEntity}.WholeDays(TimeZoneInfo)" /> was not called for it. On a field that holds a
	///     local time the day is the field's own and the zone has no effect.
	/// </summary>
	public TimeZoneInfo? WholeDayZone { get; init; }

	/// <summary>What the field means, as given to <see cref="PaginateConfigBuilder{TEntity}.Describe" />, or <see langword="null" />.</summary>
	public string? Description { get; init; }

	// The shortest value the field takes, where it measures every value and not only a pattern: a text given to FilterableWhere.
	internal int? MinValueLength { get; init; }

	/// <summary>
	///     Compares two field descriptions by value, <see cref="Operators" /> included and as a <b>set</b>, so the
	///     order it was declared in does not decide the answer. Written by hand because the synthesized version
	///     compares that member by <b>reference</b>: the set is materialized afresh on every <c>Build()</c>, so a
	///     consumer snapshotting <see cref="IPaginateConfig.FilterableFields" /> saw every filterable field report
	///     itself changed on every rebuild, while the sibling <see cref="PaginateFieldMetadata" /> compared equal.
	/// </summary>
	/// <remarks>
	///     <b>A member added to this record has to be added here and to <see cref="GetHashCode" /> too</b> — that is
	///     what a handwritten equality costs, and the compiler will not remind you.
	/// </remarks>
	public bool Equals(PaginateFilterFieldMetadata? other) {

		if (ReferenceEquals(this, other)) return true;

		return other is not null
			&& Name == other.Name
			&& Type == other.Type
			&& Badge == other.Badge
			&& Equals(WholeDayZone, other.WholeDayZone)
			&& Description == other.Description
			&& MinValueLength == other.MinValueLength
			&& PaginateStructuralEquality.SetEquals(Operators, other.Operators);

	}

	/// <summary>Hashes the same members <see cref="Equals(PaginateFilterFieldMetadata)" /> compares, so equal descriptions hash equal.</summary>
	public override int GetHashCode() {

		var hash = new HashCode();

		hash.Add(Name);
		hash.Add(Type);
		hash.Add(Badge);
		hash.Add(WholeDayZone);
		hash.Add(Description);
		hash.Add(MinValueLength);
		hash.Add(PaginateStructuralEquality.SetHash(Operators));

		return hash.ToHashCode();

	}

}

/// <summary>
///     The immutable, per-entity pagination contract: page-size and guard limits, the sortable, searchable, and
///     filterable fields, the default sort and the tie-breaker. Every <c>Paginate*Async</c> entry point takes one, and
///     it reads back as <see cref="IPaginateConfig" /> metadata for OpenAPI or a <c>/meta</c> endpoint. The constructor
///     is internal: build it with <see cref="Create(System.Action{PaginateConfigBuilder{TEntity}})" />.
/// </summary>
/// <remarks>
///     Building freezes the field dictionaries and projects the metadata lists, so build it once — a static field or a
///     DI singleton (typically behind an <see cref="IPaginateConfigProvider{TEntity}" />) is the intended home. One
///     exception, and it is the one that matters: a config whose fields are gated with
///     <see cref="PaginateConfigBuilder{TEntity}.When" /> on something caller-specific must not be shared across
///     callers — see <see cref="IPaginateConfigProvider{TEntity}.GetConfig" />.
/// </remarks>
public sealed class PaginateConfig<TEntity> : IPaginateConfig {

	private readonly FrozenDictionary<string, PaginateFilterField> _filterableFields;
	private readonly FrozenDictionary<string, PaginateSearchField<TEntity>> _searchableFields;
	private readonly IReadOnlyList<PaginateSearchField<TEntity>> _defaultSearchFields;

	private readonly FrozenDictionary<string, PaginateSortField> _sortableFields;
	private readonly IReadOnlyList<PaginateSort> _enabledDefaultSorts;
	private readonly IReadOnlyCollection<PaginateConfigProblem> _replacedFields;

	internal PaginateConfig(
		PaginateLimits limits,
		IReadOnlyList<PaginateSort> defaultSortBy,
		FrozenDictionary<string, PaginateSortField> sortableFields,
		FrozenDictionary<string, PaginateSearchField<TEntity>> searchableFields,
		FrozenDictionary<string, PaginateFilterField> filterableFields,
		bool ignoreSearchByInQueryParam,
		LambdaExpression? tieBreakerSelector,
		PaginateSortDirection tieBreakerDirection,
		IPaginateLikeStrategy? likeStrategy,
		IReadOnlyCollection<PaginateConfigProblem> replacedFields
	) {

		DefaultLimit = limits.DefaultLimit;
		MaxLimit = limits.MaxLimit;
		MaxFilterValues = limits.MaxFilterValues;
		ContainsLimit = limits.ContainsLimit;
		MaxFilterConditions = limits.MaxFilterConditions;
		MaxSortFields = limits.MaxSortFields;
		MaxSearchLength = limits.MaxSearchLength;
		MinSearchLength = limits.MinSearchLength;
		SearchMode = limits.SearchMode;
		MaxSearchWords = limits.MaxSearchWords;
		MaxOffset = limits.MaxOffset;
		UnlimitedMaxRows = limits.UnlimitedMaxRows;
		DefaultSortBy = defaultSortBy;
		_sortableFields = sortableFields;
		_searchableFields = searchableFields;
		_defaultSearchFields = [.. searchableFields.Values.Where(field => field.Condition != false)];
		_filterableFields = filterableFields;
		IgnoreSearchByInQueryParam = ignoreSearchByInQueryParam;
		TieBreakerSelector = tieBreakerSelector;
		TieBreakerDirection = tieBreakerDirection;
		LikeStrategy = likeStrategy;
		_replacedFields = replacedFields;

		SortableFields = [
			.. sortableFields.Values
				.Select(field => new PaginateFieldMetadata(field.Name, field.Type, field.Badge) { NullOrder = field.NullOrder ?? PaginateNullOrder.ProviderDefault, Description = field.Description })
		];

		SearchableFields = [
			.. searchableFields.Values
				.Select(field => new PaginateFieldMetadata(field.Name, field.Type, field.Badge) { Description = field.Description })
		];

		FilterableFields = [
			.. filterableFields.Values
				.Select(field => new PaginateFilterFieldMetadata(field.Name, field.Type, field.Operators, field.Badge) {
					WholeDayZone = field.WholeDayZone,
					Description = field.Description,
					MinValueLength = field.GetMinValueLength(MinSearchLength)
				})
		];

		// The sort side of _defaultSearchFields, and for the same reason: a default sort disabled by When(false)
		// is skipped rather than fatal, and that filter is a pure function of the config. Built here -- after
		// _sortableFields, which the lookup reads -- rather than once per request that omits sortBy, which is
		// every request from a client that trusts the server's ordering. DefaultSortBy keeps reporting every
		// declared default, disabled ones included; only the resolution result is precomputed.
		_enabledDefaultSorts = defaultSortBy.Count == 0 ? [] : defaultSortBy.Where(sort => TryGetSortableField(sort.Field, out _)).ToArray();

	}

	/// <inheritdoc />
	public int DefaultLimit { get; }

	/// <inheritdoc />
	public int MaxLimit { get; }

	/// <inheritdoc />
	public int MaxFilterValues { get; }

	/// <inheritdoc />
	public PaginateContainsLimit ContainsLimit { get; }

	/// <inheritdoc />
	public int MaxFilterConditions { get; }

	/// <inheritdoc />
	public int MaxSortFields { get; }

	/// <inheritdoc />
	public int MaxSearchLength { get; }

	/// <inheritdoc />
	public int MinSearchLength { get; }

	/// <inheritdoc />
	public PaginateSearchMode SearchMode { get; }

	/// <inheritdoc />
	public int MaxSearchWords { get; }

	/// <inheritdoc />
	public int? MaxOffset { get; }

	/// <inheritdoc />
	public int? UnlimitedMaxRows { get; }

	/// <inheritdoc />
	public IReadOnlyList<PaginateSort> DefaultSortBy { get; }

	/// <inheritdoc />
	public IReadOnlyList<PaginateFieldMetadata> SortableFields { get; }

	/// <inheritdoc />
	public IReadOnlyList<PaginateFieldMetadata> SearchableFields { get; }

	/// <inheritdoc />
	public IReadOnlyList<PaginateFilterFieldMetadata> FilterableFields { get; }

	/// <inheritdoc />
	public bool IgnoreSearchByInQueryParam { get; }

	/// <inheritdoc />
	public IPaginateLikeStrategy? LikeStrategy { get; }

	/// <summary>Optional unique key appended as the final ordering, so offset paging is deterministic.</summary>
	internal LambdaExpression? TieBreakerSelector { get; }

	internal PaginateSortDirection TieBreakerDirection { get; }

	// A field disabled by When(false) is treated as if it were not configured, so a request targeting it is rejected
	// exactly like an unknown field — no information disclosure about the existence of admin-only fields.
	internal bool TryGetSortableField(string name, out PaginateSortField field) { return _sortableFields.TryGetValue(name, out field!) && field.Condition != false; }

	internal bool TryGetSearchableField(string name, out PaginateSearchField<TEntity> field) { return _searchableFields.TryGetValue(name, out field!) && field.Condition != false; }

	internal bool TryGetFilterableField(string name, out PaginateFilterField field) { return _filterableFields.TryGetValue(name, out field!) && field.Condition != false; }

	internal IReadOnlyList<PaginateSearchField<TEntity>> GetDefaultSearchFields() { return _defaultSearchFields; }

	internal IReadOnlyList<PaginateSort> GetEnabledDefaultSorts() { return _enabledDefaultSorts; }

	/// <summary>
	///     Checks the whole configuration against the database provider of <paramref name="source" /> and returns what is wrong
	///     with it, which is nothing for a sound one. Meant for a test: <c>Assert.Empty(config.FindProblems(db.Products))</c>.
	/// </summary>
	/// <remarks>
	///     Every field is translated to SQL with every operator it allows, the fields <c>When(false)</c> switched off included,
	///     so a mistake in one of them does not wait for the first request that uses it. No query runs and no connection opens:
	///     a context with a made-up connection string will do, as long as it uses the provider the application runs on. Pass
	///     the source the endpoint pages over, with its joins and projections. What only an execution shows, e.g., a value the
	///     driver refuses, is not found. Throws when <paramref name="source" /> is not a query of an EF Core context, or does not
	///     translate by itself.
	/// </remarks>
	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public IReadOnlyList<PaginateConfigProblem> FindProblems(IQueryable<TEntity> source) {
		ArgumentNullException.ThrowIfNull(source);

		return [.. _replacedFields, .. new PaginateConfigCheck<TEntity>(source, this).Run(_sortableFields.Values, _searchableFields.Values, _filterableFields.Values)];
	}

	/// <summary>
	///     Builds an immutable <see cref="PaginateConfig{TEntity}" /> for an entity using the fluent builder, falling
	///     back to <see cref="PaginateConfigDefaults.Shared" /> for anything the builder does not set.
	/// </summary>
	public static PaginateConfig<TEntity> Create(Action<PaginateConfigBuilder<TEntity>> configure) {
		ArgumentNullException.ThrowIfNull(configure);

		var builder = new PaginateConfigBuilder<TEntity>();
		configure(builder);
		return builder.Build(null);
	}

	/// <summary>
	///     Builds an immutable <see cref="PaginateConfig{TEntity}" /> against an explicit
	///     <paramref name="defaults" /> object, which is consulted for anything the builder does not set and itself
	///     takes precedence over <see cref="PaginateConfigDefaults.Shared" />. Naming the object at the call site is
	///     how a group of configurations shares limits without any of them being ambient.
	/// </summary>
	/// <param name="defaults">Limits and guards to fall back to; a builder call always wins over these.</param>
	/// <param name="configure">Declares the limits, guards, and fields.</param>
	public static PaginateConfig<TEntity> Create(PaginateConfigDefaults defaults, Action<PaginateConfigBuilder<TEntity>> configure) {

		ArgumentNullException.ThrowIfNull(defaults);
		ArgumentNullException.ThrowIfNull(configure);

		var builder = new PaginateConfigBuilder<TEntity>();
		configure(builder);
		return builder.Build(defaults);

	}

}

/// <summary>
///     The fluent builder handed to the <see cref="PaginateConfig{TEntity}.Create(System.Action{PaginateConfigBuilder{TEntity}})" /> callback — every limit, guard, and
///     sortable, searchable, or filterable field is declared on it. <see cref="WithLimits" /> and
///     <see cref="WithTieBreaker" /> are the two required calls — <c>Build()</c> throws without either, unless a
///     <see cref="PaginateConfigDefaults" /> supplies the limits. It throws too when a
///     <see cref="DefaultSortBy" /> field is not also <c>Sortable</c>, or a field marked <see cref="When" />
///     carries no <see cref="ShowBadge" />. With the tie-breaker guaranteed, there is always an ordering, so no
///     request can reach an unordered page.
/// </summary>
public sealed class PaginateConfigBuilder<TEntity> {

	private const int DefaultMaxFilterValues = 100;
	private const int DefaultMaxFilterConditions = 20;
	private const int DefaultMaxSortFields = 5;
	private const int DefaultMaxSearchLength = 256;
	private const int DefaultMinSearchLength = 1;
	private const int DefaultMaxSearchWords = 8;
	private readonly List<PaginateSort> _defaultSortBy = [];
	private readonly Dictionary<string, PaginateFilterField> _filterableFields = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, PaginateSearchField<TEntity>> _searchableFields = new(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, PaginateSortField> _sortableFields = new(StringComparer.OrdinalIgnoreCase);

	private int? _defaultLimit;
	private bool _ignoreSearchByInQueryParam;
	// All unset rather than pre-seeded: "not configured here" is what lets the defaults object and
	// PaginateConfigDefaults.Shared be consulted before the constants above.
	private int? _maxFilterConditions;
	private int? _maxFilterValues;
	private PaginateContainsLimit? _containsLimit;
	private int? _maxLimit;
	private int? _maxSortFields;
	private int? _maxSearchLength;
	private int? _minSearchLength;
	private PaginateSearchMode? _searchMode;
	private int? _maxSearchWords;
	private int? _maxOffset;
	private int? _unlimitedMaxRows;
	private LambdaExpression? _tieBreakerSelector;
	private PaginateSortDirection _tieBreakerDirection = PaginateSortDirection.Asc;
	private IPaginateLikeStrategy? _likeStrategy;
	private PaginateNullOrder? _defaultNullOrder;
	private IPaginateFieldTarget? _lastField;
	private bool _defaultSortFollowsLastField;

	// The dictionaries hold only the last declaration of a name, so an earlier one is noted here for FindProblems.
	private readonly HashSet<PaginateConfigProblem> _replacedFields = [];

	/// <summary>Sets the default and maximum page size. Required — <c>Build()</c> throws if limits are not configured.</summary>
	public PaginateConfigBuilder<TEntity> WithLimits(int defaultLimit, int maxLimit) {

		if (defaultLimit <= 0) throw new ArgumentOutOfRangeException(nameof(defaultLimit), "Default limit must be greater than zero.");
		if (maxLimit <= 0) throw new ArgumentOutOfRangeException(nameof(maxLimit), "Max limit must be greater than zero.");
		if (defaultLimit > maxLimit) throw new ArgumentException("Default limit must not be greater than max limit.", nameof(defaultLimit));

		_defaultLimit = defaultLimit;
		_maxLimit = maxLimit;
		return this;

	}

	/// <summary>
	///     Sets DoS guard limits: maximum values per filter, maximum total filter conditions, maximum sort fields,
	///     and maximum search length — which bounds the <c>search</c> term and a <c>$ilike</c> / <c>$sw</c> /
	///     <c>$contains</c> pattern alike, because the two emit the same <c>LIKE</c>. An argument left out is not
	///     set here at all, so it falls through to the shared defaults and then to the engine's own value — naming
	///     one guard never resets the others.
	/// </summary>
	public PaginateConfigBuilder<TEntity> WithGuards(
		int? maxFilterValues = null,
		int? maxFilterConditions = null,
		int? maxSortFields = null,
		int? maxSearchLength = null
	) {
		if (maxFilterValues <= 0) throw new ArgumentOutOfRangeException(nameof(maxFilterValues), "Max filter values must be greater than zero.");
		if (maxFilterConditions <= 0) throw new ArgumentOutOfRangeException(nameof(maxFilterConditions), "Max filter conditions must be greater than zero.");
		if (maxSortFields <= 0) throw new ArgumentOutOfRangeException(nameof(maxSortFields), "Max sort fields must be greater than zero.");
		if (maxSearchLength <= 0) throw new ArgumentOutOfRangeException(nameof(maxSearchLength), "Max search length must be greater than zero.");

		_maxFilterValues = maxFilterValues ?? _maxFilterValues;
		_maxFilterConditions = maxFilterConditions ?? _maxFilterConditions;
		_maxSortFields = maxSortFields ?? _maxSortFields;
		_maxSearchLength = maxSearchLength ?? _maxSearchLength;
		return this;
	}

	/// <summary>
	///     Sets how the values of <c>$contains</c> on a collection field are counted against <c>maxFilterValues</c>.
	///     Unset, they are added up over the whole request, because each one is a condition of its own in the query and
	///     a list split over several criteria costs the database the same as one long list.
	/// </summary>
	/// <remarks>
	///     It concerns <c>$contains</c> on a collection only: <c>$in</c> and <c>$btw</c> are counted per criterion
	///     either way, and <c>$contains</c> on a string field takes one value. Raise <c>maxFilterValues</c> first when
	///     the default is too low. <see cref="PaginateContainsLimit.None" /> leaves the number of conditions to the
	///     caller, and a database refuses a statement with too many of them.
	/// </remarks>
	public PaginateConfigBuilder<TEntity> WithContainsLimit(PaginateContainsLimit limit) {
		_containsLimit = limit;
		return this;
	}

	/// <summary>
	///     Sets the minimum length of a <c>search</c> term; a shorter one is rejected rather than run. The term is
	///     measured after trimming, so it counts what is actually searched for. Defaults to 1 — any non-blank term
	///     runs. Worth raising on a resource whose search spans several unindexed text columns, where a
	///     one-character term is the cheapest way to make the database read every row.
	/// </summary>
	/// <remarks>
	///     It bounds the <c>$ilike</c> / <c>$sw</c> / <c>$contains</c> pattern on a string field too: those emit the
	///     identical <c>LIKE</c>, so guarding only the <c>search</c> term would leave the same scan reachable
	///     through any field the configuration whitelists for them. A filter value is never trimmed, so a pattern is
	///     measured as sent.
	/// </remarks>
	public PaginateConfigBuilder<TEntity> WithMinSearchLength(int minSearchLength) {
		if (minSearchLength <= 0) throw new ArgumentOutOfRangeException(nameof(minSearchLength), "Min search length must be greater than zero.");

		_minSearchLength = minSearchLength;
		return this;
	}

	/// <summary>
	///     Sets how a <c>search</c> term is read. With <see cref="PaginateSearchMode.AllWords" /> it is split into words and
	///     each of them has to be found in at least one of the searched fields, so <c>novak brno</c> finds a row with the name in one
	///     field and the city in another. Unset, the term is one piece of text, spaces included.
	/// </summary>
	/// <remarks>
	///     More than <paramref name="maxWords" /> words are a 400; left out, it falls through to the shared defaults and then
	///     to 8. <see cref="WithMinSearchLength" /> then asks the longest word, so a name with an initial still runs. The filter operators
	///     are not affected.
	/// </remarks>
	public PaginateConfigBuilder<TEntity> WithSearchMode(PaginateSearchMode mode, int? maxWords = null) {
		if (maxWords <= 0) throw new ArgumentOutOfRangeException(nameof(maxWords), "Max words must be greater than zero.");

		_searchMode = mode;
		_maxSearchWords = maxWords ?? _maxSearchWords;
		return this;
	}

	/// <summary>
	///     Caps how many rows a request may skip — <c>(page - 1) × limit</c>. A deeper page is rejected with a 400
	///     before anything is counted or fetched, because the check is arithmetic. Unset by default.
	/// </summary>
	/// <remarks>
	///     Deliberately a ceiling on the offset rather than on the page number: the offset is what the database
	///     pays for, and the page a given offset corresponds to moves with <c>limit</c>.
	/// </remarks>
	public PaginateConfigBuilder<TEntity> WithMaxOffset(int maxOffset) {
		if (maxOffset < 0) throw new ArgumentOutOfRangeException(nameof(maxOffset), "Max offset must not be negative.");

		_maxOffset = maxOffset;
		return this;
	}

	/// <summary>
	///     Opts this resource into <c>limit=-1</c>, which returns every matching row as one page.
	///     <paramref name="maxRows" /> is a mandatory ceiling: the engine fetches one row past it and answers 400
	///     instead of returning a set nobody promised would fit in memory. Without this call,
	///     <c>limit=-1</c> stays a 400, as do <c>-2</c> and <c>0</c> with or without it.
	/// </summary>
	/// <remarks>
	///     There is no ceiling-free form, and the opt-in is per resource on purpose — it is a statement that
	///     <i>this</i> collection is bounded, which is not something a global setting could know. An unlimited
	///     request must ask for page 1; pages of an unbounded set are meaningless.
	///     A <paramref name="maxRows" /> of exactly <c>int.MaxValue</c> is accepted and means what it looks like: the
	///     fetch of <c>maxRows + 1</c> is clamped to <c>int.MaxValue</c>, so no result can exceed the ceiling and the
	///     400 can never be raised. Such a read is bounded only by the memory available to hold it.
	/// </remarks>
	public PaginateConfigBuilder<TEntity> AllowUnlimited(int maxRows) {
		if (maxRows <= 0) throw new ArgumentOutOfRangeException(nameof(maxRows), "Max rows must be greater than zero.");

		_unlimitedMaxRows = maxRows;
		return this;
	}

	/// <summary>Declares <paramref name="name" /> as sortable via <c>sortBy=name:ASC|DESC</c>.</summary>
	public PaginateConfigBuilder<TEntity> Sortable<TValue>(string name, Expression<Func<TEntity, TValue>> selector) {

		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(selector);

		var field = new PaginateSortField(name, selector, typeof(TValue));
		Store(_sortableFields, name, field, "Sort");
		return Declare(field);

	}

	/// <summary>
	///     Puts the rows without a value first when the request sorts by the sortable field declared immediately before this
	///     call, ascending or descending. See <see cref="NullsLast" />.
	/// </summary>
	public PaginateConfigBuilder<TEntity> NullsFirst() { return SetNullOrder(PaginateNullOrder.First, nameof(NullsFirst)); }

	/// <summary>
	///     Puts the rows without a value last when the request sorts by the sortable field declared immediately before this
	///     call, ascending or descending. A <see cref="DefaultSortBy" /> of the field follows it too.
	/// </summary>
	/// <remarks>
	///     Where the database already sorts that way, the query stays as it is. Elsewhere it orders by whether the value is
	///     null and then by the value, and an index over the column alone does not serve that; the performance page of the
	///     documentation has the one that does.
	/// </remarks>
	public PaginateConfigBuilder<TEntity> NullsLast() { return SetNullOrder(PaginateNullOrder.Last, nameof(NullsLast)); }

	private PaginateConfigBuilder<TEntity> SetNullOrder(PaginateNullOrder order, string method) {

		// DefaultSortBy names a field of its own, so after it the call would read as that field's and land on another.
		if (_lastField is not PaginateSortField field || _defaultSortFollowsLastField) {
			throw new InvalidOperationException($"{method} must be called immediately after the Sortable field it is for.");
		}

		field.NullOrder = order;
		return this;

	}

	/// <summary>
	///     Sets where a sort puts null values on every sortable field that has no <see cref="NullsFirst" /> or
	///     <see cref="NullsLast" /> of its own and can be null: its type is nullable, or it is read through a member that is.
	///     The tie-breaker is left alone.
	/// </summary>
	/// <remarks>
	///     It costs what <see cref="NullsLast" /> does, on each of those fields. A computed value, such as an aggregate, counts
	///     by its type; call <see cref="NullsLast" /> on it when the type says it cannot be null and the database disagrees.
	/// </remarks>
	public PaginateConfigBuilder<TEntity> WithDefaultNullOrder(PaginateNullOrder order) {
		_defaultNullOrder = order;
		return this;
	}

	/// <summary>Adds a default sort applied when the request supplies no <c>sortBy</c>. The field must also be <c>Sortable</c>.</summary>
	public PaginateConfigBuilder<TEntity> DefaultSortBy(string field, PaginateSortDirection direction = PaginateSortDirection.Asc) {
		ArgumentException.ThrowIfNullOrWhiteSpace(field);

		_defaultSortBy.Add(new PaginateSort(field, direction));
		_defaultSortFollowsLastField = true;
		return this;
	}

	/// <summary>
	///     Configures a unique key (typically the primary key) appended as the final ordering on every query, so
	///     offset paging stays deterministic even when the primary sort is absent or non-unique. <b>Required</b>:
	///     <c>Build()</c> throws without it, because paging an ambiguously ordered set can return the same row on
	///     two pages and skip another.
	/// </summary>
	/// <remarks>
	///     Required outright rather than "a default sort or a tie-breaker": a <see cref="DefaultSortBy" /> field is
	///     filtered through <see cref="When" /> and this one is not, so the weaker rule would pass for a
	///     configuration whose only default is disabled for a caller and still leave nothing to order by.
	/// </remarks>
	public PaginateConfigBuilder<TEntity> WithTieBreaker<TValue>(Expression<Func<TEntity, TValue>> selector, PaginateSortDirection direction = PaginateSortDirection.Asc) {
		ArgumentNullException.ThrowIfNull(selector);

		_tieBreakerSelector = selector;
		_tieBreakerDirection = direction;
		return this;
	}

	/// <summary>
	///     When enabled, the <c>searchBy</c> query parameter is ignored, search always spans all searchable fields, and
	///     <c>meta.searchBy</c> stays empty so the response does not name them.
	/// </summary>
	public PaginateConfigBuilder<TEntity> IgnoreSearchByInQueryParam(bool ignore = true) {
		_ignoreSearchByInQueryParam = ignore;
		return this;
	}

	/// <summary>
	///     Gives this configuration its own pattern-match strategy, overriding
	///     <see cref="PaginateLikeDefaults.Strategy" /> for every <c>search</c> and pattern filter built from it.
	///     Unset by default, in which case the process-wide strategy applies as before.
	/// </summary>
	/// <remarks>
	///     What it is for: <c>UseLikeStrategy(...)</c> and <c>UsePostgreSql()</c> assign a process-wide static, so a
	///     host holding two <c>DbContext</c>s on different providers cannot have both — and
	///     <see cref="IPaginateLikeStrategy.BuildLike" /> is handed no provider to dispatch on, so a strategy cannot
	///     decide for itself either. Naming the strategy on the configuration that targets a given provider is the
	///     way out; it is resolved per query, so nothing else has to know which one is registered.
	/// </remarks>
	public PaginateConfigBuilder<TEntity> WithLikeStrategy(IPaginateLikeStrategy strategy) {
		ArgumentNullException.ThrowIfNull(strategy);

		_likeStrategy = strategy;
		return this;
	}

	/// <summary>Declares a string field included in free-text <c>search</c> (and addressable via <c>searchBy</c>).</summary>
	public PaginateConfigBuilder<TEntity> Searchable(string name, Expression<Func<TEntity, string?>> selector) {

		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(selector);

		return DeclareSearch(new PaginateTextSearchField<TEntity>(name, selector));

	}

	/// <summary>
	///     Declares a field <c>search</c> finds by its whole value, e.g., an order number beside the customer's name:
	///     <c>.SearchableValue("number", x =&gt; x.Number)</c>. The term is read like a filter value of the same type and compared
	///     like <c>$eq</c>, so an index on the column serves it. A term that is no value of the type leaves this field out; the other
	///     searched fields decide.
	/// </summary>
	/// <remarks>
	///     A part of a number is found with <see cref="Searchable" /> over <c>x =&gt; x.Number.ToString()</c>, which no index on
	///     the column serves. Throws for a type nothing can read a value into.
	/// </remarks>
	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public PaginateConfigBuilder<TEntity> SearchableValue<TValue>(string name, Expression<Func<TEntity, TValue>> selector) {

		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(selector);

		return DeclareSearch(new PaginateValueSearchField<TEntity, TValue>(name, selector));

	}

	/// <summary>
	///     Declares a field <c>search</c> finds by a condition of your own over the row and the term, e.g., a text in a child row:
	///     <c>.SearchableWhere("tags", (x, term) =&gt; x.Tags.Any(t =&gt; PaginateFunctions.Matches(t.Name, term)))</c>. It joins
	///     the other searched fields with <c>OR</c> and takes part in <c>searchBy</c> as they do.
	/// </summary>
	/// <remarks>
	///     The term is trimmed, within the length guards, and sent as a parameter; under <see cref="PaginateSearchMode.AllWords" /> the
	///     condition gets one word at a time. Compare text with <see cref="PaginateFunctions.Matches" />, which compares the way the
	///     other fields do. The database has to be able to translate the condition, and on a plain <see cref="IQueryable" /> it runs as
	///     written, so a missing parent in it throws.
	/// </remarks>
	public PaginateConfigBuilder<TEntity> SearchableWhere(string name, Expression<Func<TEntity, string, bool>> condition) {

		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(condition);

		return DeclareSearch(new PaginatePredicateSearchField<TEntity>(name, condition));

	}

	/// <summary>
	///     Declares a scalar field as filterable via <c>filter.&lt;name&gt;=$op:value</c>, whitelisting every operator
	///     the engine can build for <typeparamref name="TValue" /> — see <see cref="PaginateFilterOperators.For{TValue}" />
	///     for the derivation and its limits. Throws when the type has no derivation; such a field takes the overload
	///     with an explicit operator list.
	/// </summary>
	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public PaginateConfigBuilder<TEntity> Filterable<TValue>(string name, Expression<Func<TEntity, TValue>> selector) {

		// Guarded here as well as in the target overload: the derivation is an *argument* to that overload, so it
		// runs first, and Filterable<Category>(null!, …) reported the derivation failure instead of the null name.
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(selector);

		return Filterable(name, selector, PaginateFilterOperators.For<TValue>());

	}

	/// <summary>
	///     Declares a collection/navigation field as filterable, whitelisting every operator the engine can build for
	///     <typeparamref name="TValue" /> — the <see cref="PaginateFilterOperators.For{TValue}" /> derivation, exactly as
	///     the scalar shorthand above. Throws when the type has no derivation.
	/// </summary>
	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public PaginateConfigBuilder<TEntity> FilterableMany<TElement, TValue>(
		string name,
		Expression<Func<TEntity, IEnumerable<TElement>>> collectionSelector,
		Expression<Func<TElement, TValue>> valueSelector
	) {
		// Same ordering as the scalar shorthand above.
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(collectionSelector);
		ArgumentNullException.ThrowIfNull(valueSelector);

		return FilterableMany(name, collectionSelector, valueSelector, PaginateFilterOperators.For<TValue>());
	}

	/// <summary>
	///     Declares a scalar field as filterable via <c>filter.&lt;name&gt;=$op:value</c>, restricted to the supplied
	///     <paramref name="operators" /> (at least one is required).
	/// </summary>
	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public PaginateConfigBuilder<TEntity> Filterable<TValue>(
		string name,
		Expression<Func<TEntity, TValue>> selector,
		params PaginateFilterOperator[] operators
	) {
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(selector);

		return DeclareFilter(new PaginateScalarFilterField<TEntity, TValue>(name, selector, typeof(TValue), BuildOperatorSet(operators)));
	}

	/// <summary>
	///     Declares a collection/navigation field as filterable: the operator is matched against the value selected
	///     from any element (translated to an <c>Any(...)</c> predicate), e.g., filter orders by any line's product id.
	/// </summary>
	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public PaginateConfigBuilder<TEntity> FilterableMany<TElement, TValue>(
		string name,
		Expression<Func<TEntity, IEnumerable<TElement>>> collectionSelector,
		Expression<Func<TElement, TValue>> valueSelector,
		params PaginateFilterOperator[] operators
	) {
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(collectionSelector);
		ArgumentNullException.ThrowIfNull(valueSelector);

		return DeclareFilter(new PaginateCollectionFilterField<TEntity, TElement>(name, collectionSelector, valueSelector, typeof(TValue), BuildOperatorSet(operators)));
	}

	/// <summary>
	///     Declares a filter with a condition of your own over the row and the value of the request, e.g., one filter over two
	///     columns: <c>.FilterableWhere&lt;string&gt;("person", (x, value) =&gt; PaginateFunctions.Matches(x.FirstName, value) ||
	///     PaginateFunctions.Matches(x.LastName, value))</c>. A client sends <c>filter.person=$eq:nov</c>; <c>$eq</c> is the only
	///     operator, and <c>$not</c>, <c>$and</c>, and <c>$or</c> work around it.
	/// </summary>
	/// <remarks>
	///     <typeparamref name="TValue" /> has to be written out, because the compiler cannot infer it. The value is parsed like any
	///     other filter value and sent as a parameter. A text must not be empty nor longer than <c>MaxSearchLength</c>, and where it goes
	///     to <see cref="PaginateFunctions.Matches" /> it has to reach <see cref="WithMinSearchLength" /> as well. The database has to be
	///     able to translate the condition, and on a plain <see cref="IQueryable" /> it runs as written, so a missing parent in it
	///     throws.
	/// </remarks>
	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public PaginateConfigBuilder<TEntity> FilterableWhere<TValue>(string name, Expression<Func<TEntity, TValue, bool>> condition) {
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(condition);

		return DeclareFilter(new PaginatePredicateFilterField<TEntity, TValue>(name, condition));
	}

	private PaginateConfigBuilder<TEntity> DeclareSearch(PaginateSearchField<TEntity> field) {
		Store(_searchableFields, field.Name, field, "Search");
		return Declare(field);
	}

	private PaginateConfigBuilder<TEntity> DeclareFilter(PaginateFilterField field) {
		Store(_filterableFields, field.Name, field, "Filter");
		return Declare(field);
	}

	private void Store<TField>(Dictionary<string, TField> fields, string name, TField field, string purpose) {
		if (fields.ContainsKey(name)) _replacedFields.Add(new PaginateConfigProblem(name, PaginateConfigProblemKind.DuplicateField, $"{purpose} '{name}': declared more than once; only the last declaration is used."));

		fields[name] = field;
	}

	private PaginateConfigBuilder<TEntity> Declare(IPaginateFieldTarget field) {
		_lastField = field;
		_defaultSortFollowsLastField = false;
		return this;
	}

	/// <summary>
	///     Makes a date without a time stand for its whole day in UTC on the filterable field declared immediately before
	///     this call. See <see cref="WholeDays(TimeZoneInfo)" />.
	/// </summary>
	public PaginateConfigBuilder<TEntity> WholeDays() { return WholeDays(TimeZoneInfo.Utc); }

	/// <summary>
	///     Makes a date without a time stand for its whole day in <paramref name="zone" /> on the filterable field declared
	///     immediately before this call: <c>$eq:2026-08-23</c> matches everything of that day, and <c>$btw</c> and <c>$lte</c>
	///     include the last day to its end. A value that carries a time keeps its meaning. Without this call a date is midnight
	///     in UTC on a <see cref="DateTime" /> or <see cref="DateTimeOffset" /> field.
	/// </summary>
	/// <remarks>
	///     The field has to hold a date with a time and be comparable, otherwise the call throws. The zone does not apply to
	///     a type that holds a local time, where a day needs none. The zone is fixed when the configuration is built, so
	///     a configuration that takes it from the user must not be shared between users in different zones.
	/// </remarks>
	public PaginateConfigBuilder<TEntity> WholeDays(TimeZoneInfo zone) {

		ArgumentNullException.ThrowIfNull(zone);
		if (_lastField is not PaginateFilterField field) throw new InvalidOperationException("WholeDays must be called immediately after a Filterable or FilterableMany field.");

		field.UseWholeDays(zone);
		return this;

	}

	/// <summary>
	///     Says what the field declared immediately before this call means, e.g., <c>.Describe("Publication time in UTC.")</c>. The
	///     text is in the field's metadata and in the generated OpenAPI document, where Markdown is rendered. It belongs to that one
	///     declaration: a field that is both sortable and filterable is described at each of them.
	/// </summary>
	public PaginateConfigBuilder<TEntity> Describe(string description) {

		ArgumentException.ThrowIfNullOrWhiteSpace(description);
		if (_lastField is null || _defaultSortFollowsLastField) {
			throw new InvalidOperationException("Describe must be called immediately after the Sortable, Searchable, or Filterable field it is for.");
		}

		_lastField.Description = description;
		return this;

	}

	/// <summary>
	///     Attaches a <see cref="PaginateBadge" /> to the field declared immediately before this call — e.g.,
	///     <c>.Sortable("slug", a =&gt; a.Slug).ShowBadge("Public", "language-public")</c>. The badge is surfaced in the
	///     generated OpenAPI metadata and rendered as a chip by the API reference UI. <paramref name="cssClass" /> is an
	///     optional CSS class you then color via the renderer's custom CSS. It is emitted verbatim and not validated:
	///     which classes survive is the renderer's rule, not this library's (Scalar, for one, keeps only
	///     <c>language-*</c> on inline code). Omit it for a neutral chip. Throws if called before any field.
	/// </summary>
	public PaginateConfigBuilder<TEntity> ShowBadge(string name, string? cssClass = null) {

		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		if (_lastField is null) {
			throw new InvalidOperationException("ShowBadge must be called immediately after a Sortable, Searchable, or Filterable field.");
		}

		_lastField.Badge = new PaginateBadge(name, cssClass);
		return this;

	}

	/// <summary>
	///     Marks the field declared immediately before this call as conditional: it stays documented in OpenAPI (the
	///     widest surface) but at query time is treated as not configured whenever <paramref name="condition" /> is
	///     <c>false</c>, so a request targeting it gets a 400. Must be paired with <see cref="ShowBadge" /> so the
	///     condition is visible in the docs — <c>Build()</c> throws otherwise. The consumer evaluates the boolean itself
	///     (e.g., from the current user's role), keeping the library auth-agnostic.
	/// </summary>
	public PaginateConfigBuilder<TEntity> When(bool condition) {

		if (_lastField is null) {
			throw new InvalidOperationException("When must be called immediately after a Sortable, Searchable, or Filterable field.");
		}

		_lastField.Condition = condition;
		return this;

	}

	internal PaginateConfig<TEntity> Build(PaginateConfigDefaults? defaults) {

		// Outward from the most specific: this builder, then the defaults object handed to Create, then the
		// process-wide Shared one, then the engine's constant. Read once, here, and this is now the only reader
		// -- Create(Action) passes no object rather than reading Shared itself, because two reads either side of
		// the caller's configure callback can resolve one limit from each of two objects and produce a config
		// neither describes. A config still does not observe an assignment made after its build.
		var shared = PaginateConfigDefaults.Shared;

		if (Resolve(_defaultLimit, d => d.DefaultLimit) is not { } defaultLimit
			|| Resolve(_maxLimit, d => d.MaxLimit) is not { } maxLimit
		) {
			throw new InvalidOperationException("Pagination limits must be configured explicitly via WithLimits(defaultLimit, maxLimit).");
		}

		// The builder methods reject a nonsense value at the call site, but a defaults object is a plain record
		// whose init accessors cannot, so whatever survives resolution is checked once here. Skipping it would
		// let `new PaginateConfigDefaults { MaxOffset = -1 }` refuse every request including page 1.
		// Ahead of the pairing check below, so a zero maximum is reported as itself rather than as
		// "default 5 exceeds max 0", which names the wrong value.
		Positive(defaultLimit, nameof(PaginateConfigDefaults.DefaultLimit));
		Positive(maxLimit, nameof(PaginateConfigDefaults.MaxLimit));

		// Deferred to here rather than checked in WithLimits. The two halves may now arrive from
		// different places -- a shared MaxLimit under a per-config DefaultLimit is a legitimate combination, and
		// an incompatible one is still a configuration error rather than a request error.
		if (defaultLimit > maxLimit) {
			throw new InvalidOperationException($"Default limit {defaultLimit} must not be greater than max limit {maxLimit}.");
		}

		var limits = new PaginateLimits(
			defaultLimit,
			maxLimit,
			Resolve(_maxFilterValues, d => d.MaxFilterValues) ?? DefaultMaxFilterValues,
			Resolve(_containsLimit, d => d.ContainsLimit) ?? PaginateContainsLimit.PerRequest,
			Resolve(_maxFilterConditions, d => d.MaxFilterConditions) ?? DefaultMaxFilterConditions,
			Resolve(_maxSortFields, d => d.MaxSortFields) ?? DefaultMaxSortFields,
			Resolve(_maxSearchLength, d => d.MaxSearchLength) ?? DefaultMaxSearchLength,
			Resolve(_minSearchLength, d => d.MinSearchLength) ?? DefaultMinSearchLength,
			Resolve(_searchMode, d => d.SearchMode) ?? PaginateSearchMode.Phrase,
			Resolve(_maxSearchWords, d => d.MaxSearchWords) ?? DefaultMaxSearchWords,
			Resolve(_maxOffset, d => d.MaxOffset),
			_unlimitedMaxRows
		);

		Positive(limits.MaxFilterValues, nameof(PaginateConfigDefaults.MaxFilterValues));
		Positive(limits.MaxFilterConditions, nameof(PaginateConfigDefaults.MaxFilterConditions));
		Positive(limits.MaxSortFields, nameof(PaginateConfigDefaults.MaxSortFields));
		Positive(limits.MaxSearchLength, nameof(PaginateConfigDefaults.MaxSearchLength));
		Positive(limits.MinSearchLength, nameof(PaginateConfigDefaults.MinSearchLength));
		Positive(limits.MaxSearchWords, nameof(PaginateConfigDefaults.MaxSearchWords));

		if (limits.MaxOffset < 0) throw new InvalidOperationException($"{nameof(PaginateConfigDefaults.MaxOffset)} must not be negative.");

		if (limits.MinSearchLength > limits.MaxSearchLength) {
			throw new InvalidOperationException($"Min search length {limits.MinSearchLength} must not be greater than max search length {limits.MaxSearchLength}.");
		}

		foreach (var sort in _defaultSortBy.Where(sort => !_sortableFields.ContainsKey(sort.Field))) {
			throw new InvalidOperationException($"Default sort field '{sort.Field}' is not sortable.");
		}

		// Required outright, rather than "a default sort or a tie-breaker". The weaker rule does not hold: a
		// DefaultSortBy field is filtered through When(...), so a config whose only default is disabled for this
		// caller would pass the build check and still have nothing to order by at request time. One rule that is
		// always true costs one line on a config that already has to call WithLimits.
		if (_tieBreakerSelector is null) {
			throw new InvalidOperationException("A pagination configuration requires WithTieBreaker(...): offset paging over a non-unique order can return the same row on two pages and skip another. Pass the entity's primary key, e.g. WithTieBreaker(x => x.Id).");
		}

		var allFields = _sortableFields.Values.Cast<IPaginateFieldTarget>().Concat(_searchableFields.Values).Concat(_filterableFields.Values);
		if (allFields.Any(field => field.Condition.HasValue && field.Badge is null)) {
			throw new InvalidOperationException("A field configured with .When(...) must also declare .ShowBadge(...) so the condition is documented in the OpenAPI output.");
		}

		// An explicit operator list is the only way an operator the field's type cannot carry gets in -- the
		// shorthand derives a buildable set. Left unchecked, it builds fine and then answers 400 to every request
		// that uses it, blaming a caller who cannot act on it, while the generated OpenAPI advertises the
		// operator and may even demonstrate it. A configuration defect belongs here, not in the response.
		foreach (var field in _filterableFields.Values) {
			foreach (var filterOperator in field.Operators.Where(filterOperator => !field.Supports(filterOperator))) {
				throw new InvalidOperationException($"Filter '{field.Name}' allows operator '{PaginateFilterParser.GetOperatorToken(filterOperator)}', which the engine cannot build for type '{field.Type.Name}'. Drop the operator, or declare the field without an explicit list to take the operators its type supports.");
			}
		}

		if (Resolve(_defaultNullOrder, d => d.NullOrder) is { } nullOrder and not PaginateNullOrder.ProviderDefault) {
			foreach (var field in _sortableFields.Values.Where(field => field.CanBeNull())) field.NullOrder ??= nullOrder;
		}

		var defaultSortBy = _defaultSortBy.Count == 0 ? [] : _defaultSortBy.ToArray();

		return new PaginateConfig<TEntity>(
			limits,
			defaultSortBy,
			_sortableFields.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
			_searchableFields.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
			_filterableFields.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
			_ignoreSearchByInQueryParam,
			_tieBreakerSelector,
			_tieBreakerDirection,
			_likeStrategy,
			[.. _replacedFields]
		);

		T? Resolve<T>(T? own, Func<PaginateConfigDefaults, T?> read) where T : struct { return own ?? (defaults is null ? null : read(defaults)) ?? read(shared); }

	}

	private static void Positive(int value, string name) {
		if (value <= 0) throw new InvalidOperationException($"{name} must be greater than zero.");
	}

	// Frozen rather than a HashSet: the set is built once per field at Build() and then only read -- once per
	// filter criterion by the engine's allowlist check, and again per field by the OpenAPI transformer.
	// Enumeration order is not part of the bargain either way, which is why the transformer picks its example
	// operator and orders its token list by an explicit rule rather than by whatever comes out first.
	private static FrozenSet<PaginateFilterOperator> BuildOperatorSet(PaginateFilterOperator[] operators) {
		return operators.Length > 0 ? operators.ToFrozenSet() : throw new ArgumentException("At least one filter operator must be configured.", nameof(operators));
	}

}

/// <summary>The resolved limits of one configuration, gathered so the config constructor is not a row of adjacent ints.</summary>
internal readonly record struct PaginateLimits(
	int DefaultLimit,
	int MaxLimit,
	int MaxFilterValues,
	PaginateContainsLimit ContainsLimit,
	int MaxFilterConditions,
	int MaxSortFields,
	int MaxSearchLength,
	int MinSearchLength,
	PaginateSearchMode SearchMode,
	int MaxSearchWords,
	int? MaxOffset,
	int? UnlimitedMaxRows
);
