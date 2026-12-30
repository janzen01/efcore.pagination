using Janzen.Pagination.EntityFrameworkCore.Configuration;
using Janzen.Pagination.EntityFrameworkCore.Engine;
using Janzen.Pagination.EntityFrameworkCore.Like;
using Janzen.Pagination.EntityFrameworkCore.Links;
using Janzen.Pagination.EntityFrameworkCore.Model;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;

namespace Janzen.Pagination.EntityFrameworkCore;

/// <summary>
///     The four pagination entry points on <c>IQueryable&lt;TEntity&gt;</c>: <c>PaginateAsync</c>,
///     <c>PaginateSelectAsync</c>, <c>PaginateSelectMapAsync</c>, and <c>PaginateMapAsync</c>, each with an optional
///     <see cref="PaginateLinkContext" /> — the ASP.NET Core package mirrors the same four names with an
///     <c>HttpRequest</c> in its place. One per projection strategy, deliberately not overloads of one name, so the
///     call site names the strategy it uses: <c>Select</c> produces the shape in SQL, <c>Map</c> in memory over the
///     page rows. The engine builds expression trees and uses reflection, so all four carry
///     <c>[RequiresUnreferencedCode]</c> / <c>[RequiresDynamicCode]</c> — not trim- or AOT-safe.
/// </summary>
public static class PaginateQueryableExtensions {

	internal const string AotIncompatibleMessage =
		"Janzen.Pagination builds LINQ expression trees and uses reflection (projection mapping, MakeGenericMethod); it is not compatible with trimming or Native AOT.";

	// AsNoTracking has a `where TEntity : class` constraint that the engine's unconstrained TEntity cannot satisfy,
	// so it is reached reflectively (only on real EF providers) — once per closed T, through NoTracking<T> below,
	// rather than on every request.
	private readonly static MethodInfo AsNoTrackingMethod = typeof(EntityFrameworkQueryableExtensions)
		.GetMethods()
		.Single(method => method is { Name: nameof(EntityFrameworkQueryableExtensions.AsNoTracking), IsGenericMethodDefinition: true } && method.GetParameters().Length == 1);

	[RequiresUnreferencedCode(AotIncompatibleMessage)]
	[RequiresDynamicCode(AotIncompatibleMessage)]
	private static IQueryable<TEntity> ApplyFilters<TEntity>(
		IQueryable<TEntity> query,
		PaginateQuery request,
		PaginateConfig<TEntity> config,
		PaginateExpressionContext context
	) {

		if (request.Filters.Count == 0) return query;

		var entity = Expression.Parameter(typeof(TEntity), "item");

		Expression? aggregate = null;
		int conditionCount = 0;
		int containsValueCount = 0;
		int dayCount = 0;

		// Field lookup is case-insensitive, but a hand-built Filters map need not be -- the type's own default
		// is an ordinal dictionary -- so two keys can resolve to one configured field. Their criteria are then
		// ANDed as if they came from different fields and the page comes back empty with nothing to say why.
		// Only the documented direct-construction path can reach this; the model binder collapses the keys
		// first. Built only when there is a second entry to collide with, and keyed by the field's canonical
		// name, which is what both spellings resolved to.
		Dictionary<string, string>? claimed = request.Filters.Count > 1 ? new(StringComparer.Ordinal) : null;

		foreach ((string fieldName, var values) in request.Filters) {

			if (!config.TryGetFilterableField(fieldName, out var field)) throw new PaginateQueryException($"Filter for field '{fieldName}' is not configured.") { Code = PaginateQueryError.FilterFieldNotConfigured };

			if (claimed is not null && !claimed.TryAdd(field.Name, fieldName)) {
				throw new PaginateQueryException($"Filter for field '{fieldName}' repeats '{claimed[field.Name]}'; combine the criteria in one entry.") { Code = PaginateQueryError.DuplicateFilterField };
			}

			Expression? fieldExpression = null;

			foreach (string rawValue in values) {

				if (++conditionCount > config.MaxFilterConditions) {
					throw new PaginateQueryException($"Too many filter conditions; at most {config.MaxFilterConditions} are allowed.") { Code = PaginateQueryError.TooManyFilterConditions };
				}

				var criterion = PaginateFilterParser.Parse(fieldName, rawValue);

				// A connector says how this criterion joins the one before it, so on the first one it has nothing
				// to join to. It used to be read and discarded, which is silent for a single field -- and wrong
				// across fields, which are always ANDed: a caller prefixing every criterion with $or: meant them
				// as alternatives and got an empty page instead.
				if (fieldExpression is null && criterion.Connector is { } leading) {
					throw new PaginateQueryException($"Filter '{fieldName}' must not begin with '{PaginateFilterParser.GetConnectorToken(leading)}'; a connector joins a criterion to the one before it.") { Code = PaginateQueryError.FilterConnectorMisplaced };
				}

				bool isCollectionContains = criterion.Operator == PaginateFilterOperator.Contains && field.Type != typeof(string);
				int maxFilterValues = isCollectionContains && config.ContainsLimit == PaginateContainsLimit.None ? int.MaxValue : config.MaxFilterValues;

				var criterionExpression = field.BuildExpression(entity, criterion, context, maxFilterValues);

				// Each value is a condition of its own there, so a list split over criteria or fields costs as much as one
				// long list. Checked after the build, which has already bounded this one list and names its field.
				if (isCollectionContains && config.ContainsLimit == PaginateContainsLimit.PerRequest) {
					containsValueCount += criterion.Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Length;
					if (containsValueCount > config.MaxFilterValues) {
						throw new PaginateQueryException($"Too many '$contains' values; at most {config.MaxFilterValues} are allowed in one request.") { Code = PaginateQueryError.TooManyFilterValues };
					}
				}

				// Each day of an '$in' is a condition of its own as well, with two parameters.
				if ((dayCount += field.CountDays(criterion)) > config.MaxFilterValues) {
					throw new PaginateQueryException($"Too many days in '$in'; at most {config.MaxFilterValues} are allowed in one request.") { Code = PaginateQueryError.TooManyFilterValues };
				}

				fieldExpression = fieldExpression is null
					? criterionExpression
					: criterion.Connector == PaginateFilterConnector.Or
						? Expression.OrElse(fieldExpression, criterionExpression)
						: Expression.AndAlso(fieldExpression, criterionExpression);

			}

			if (fieldExpression is null) continue;

			aggregate = aggregate is null ? fieldExpression : Expression.AndAlso(aggregate, fieldExpression);

		}

		return aggregate is null ? query : query.Where(Expression.Lambda<Func<TEntity, bool>>(aggregate, entity));

	}

	/// <summary>
	///     Applies <paramref name="search" />, the trimmed term or <see langword="null" /> for none, and reports
	///     through <paramref name="searchFields" /> which searchable fields it actually ran over — the request's
	///     <c>searchBy</c>, or every configured field when it was omitted. That resolution is the half a client
	///     cannot perform, so it is what <c>meta.searchBy</c> carries; empty when no search ran, or when the config
	///     sets <c>IgnoreSearchByInQueryParam()</c>.
	/// </summary>
	[RequiresUnreferencedCode(AotIncompatibleMessage)]
	[RequiresDynamicCode(AotIncompatibleMessage)]
	private static IQueryable<TEntity> ApplySearch<TEntity>(
		IQueryable<TEntity> query,
		PaginateQuery request,
		string? search,
		PaginateConfig<TEntity> config,
		PaginateExpressionContext context,
		out IReadOnlyList<string> searchFields
	) {

		searchFields = [];

		if (search is null) {
			// No search runs, but a supplied searchBy is still validated: an unknown or repeated field is a client bug
			// either way, and silently ignoring it here is what makes "search does nothing" hard to diagnose.
			if (request.SearchBy.Count > 0) ResolveSearchFields(request, config);

			return query;
		}

		// The search term takes its own path to the provider — it is never converted, so PaginateFilterParser's
		// guard cannot see it.
		PaginateInputGuard.RejectNul(search, "Search term");

		if (search.Length > config.MaxSearchLength) {
			throw new PaginateQueryException($"Search term must not exceed {config.MaxSearchLength} characters.") { Code = PaginateQueryError.SearchTermTooLong };
		}

		bool byWords = config.SearchMode == PaginateSearchMode.AllWords;
		string[] words = byWords ? search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) : [search];

		// Counted as sent, a repeated word included.
		if (byWords && words.Length > config.MaxSearchWords) {
			throw new PaginateQueryException($"Search term must not have more than {config.MaxSearchWords} words.") { Code = PaginateQueryError.TooManySearchWords };
		}

		// The longest word, because an index that serves it serves the short ones next to it too. Asking the same of every
		// word would refuse a name with an initial.
		if (words.Max(word => word.Length) < config.MinSearchLength) {
			throw new PaginateQueryException($"Search term must {(byWords ? "have a word of" : "be")} at least {config.MinSearchLength} characters.") { Code = PaginateQueryError.SearchTermTooShort };
		}

		var fields = ResolveSearchFields(request, config);
		if (fields.Count == 0) throw new PaginateQueryException("Search is not configured for this resource.") { Code = PaginateQueryError.SearchNotConfigured };

		// Withheld when the config ignores searchBy: that option exists to keep the field names from callers, and
		// the echo would list every one of them.
		if (!config.IgnoreSearchByInQueryParam) searchFields = fields.Select(field => field.Name).ToArray();

		var entity = Expression.Parameter(typeof(TEntity), "item");

		// Folded the way ApplyFilters folds rather than through a query comprehension: the two stages do the same
		// thing and now say so.
		Expression? aggregate = null;

		// Compared by code point: LIKE is case-sensitive on some databases, where dropping ANN after ann would widen the result.
		foreach (string word in words.Distinct(StringComparer.Ordinal)) {

			var pattern = PaginateExpressionUtils.BuildLikePattern(word, false, context);

			// A field that cannot hold the word, a number asked for a name, answers null. When none can, no row matches.
			var found = fields
				.Select(field => field.BuildExpression(entity, word, pattern, context))
				.OfType<Expression>()
				.DefaultIfEmpty(Expression.Constant(false))
				.Aggregate(Expression.OrElse);

			aggregate = aggregate is null ? found : Expression.AndAlso(aggregate, found);

		}

		return aggregate is null ? query : query.Where(Expression.Lambda<Func<TEntity, bool>>(aggregate, entity));

	}

	private static IReadOnlyList<PaginateSearchField<TEntity>> ResolveSearchFields<TEntity>(PaginateQuery request, PaginateConfig<TEntity> config) {

		if (config.IgnoreSearchByInQueryParam || request.SearchBy.Count == 0) return config.GetDefaultSearchFields();

		List<PaginateSearchField<TEntity>> fields = [];
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		foreach (string fieldName in request.SearchBy) {
			if (!config.TryGetSearchableField(fieldName, out var field)) throw new PaginateQueryException($"Search for field '{fieldName}' is not configured.") { Code = PaginateQueryError.SearchFieldNotConfigured };
			if (!seen.Add(fieldName)) throw new PaginateQueryException($"Search field '{fieldName}' is specified more than once.") { Code = PaginateQueryError.DuplicateSearchField };

			fields.Add(field);
		}

		return fields;

	}

	/// <summary>
	///     Validates the sort and resolves it to ordering keys, the tie-breaker appended last, alongside the same
	///     order in wire form for <c>meta.sortBy</c> — canonical field names, tie-breaker excluded. Kept separate from
	///     applying them because the validation belongs <b>before</b> the count: resolution used to live inside the
	///     non-empty branch, so a request that matched nothing — or asked for a page past the end — never had its
	///     <c>sortBy</c> checked at all, and answered 200 to a name that does not exist.
	/// </summary>
	private static (IReadOnlyList<(LambdaExpression Selector, bool Descending, PaginateNullOrder Nulls)> Keys, IReadOnlyList<string> Tokens) ResolveSorts<TEntity>(
		PaginateQuery request,
		PaginateConfig<TEntity> config
	) {

		IReadOnlyList<PaginateSort> sorts;

		if (request.SortBy.Count == 0) {
			// Default sort must not fail when a default field is disabled by When(false) for this caller -- the
			// config precomputed that filter at Build(), so this arm is a read rather than a per-request pass.
			sorts = config.GetEnabledDefaultSorts();
		} else {

			if (request.SortBy.Count > config.MaxSortFields) {
				throw new PaginateQueryException($"Too many sort fields; at most {config.MaxSortFields} are allowed.") { Code = PaginateQueryError.TooManySortFields };
			}

			sorts = [.. request.SortBy.Select(PaginateExpressionUtils.ParseSort)];

			// Symmetric with searchBy, whose published reason is "so a client cannot ship a typo that silently
			// does nothing". A repeated field used to be accepted: the second key ordered nothing, consumed a
			// MaxSortFields slot and was echoed back in meta.sortBy as if it had.
			var requested = new HashSet<string>(sorts.Count, StringComparer.OrdinalIgnoreCase);

			foreach (var sort in sorts) {
				if (!requested.Add(sort.Field)) {
					throw new PaginateQueryException($"Sort field '{sort.Field}' is specified more than once.") { Code = PaginateQueryError.DuplicateSortField };
				}
			}

		}

		List<(LambdaExpression Selector, bool Descending, PaginateNullOrder Nulls)> keys = [];
		List<string> tokens = [];

		foreach (var sort in sorts) {

			if (!config.TryGetSortableField(sort.Field, out var field)) throw new PaginateQueryException($"Sort for field '{sort.Field}' is not configured.") { Code = PaginateQueryError.SortFieldNotConfigured };

			keys.Add((field.Selector, sort.Direction == PaginateSortDirection.Desc, field.NullOrder ?? PaginateNullOrder.ProviderDefault));
			// The configured name, not the requested spelling: field lookup is case-insensitive, so echoing the
			// request back would report 'COLOR:DESC' for a field the rest of the contract calls 'color'.
			tokens.Add(PaginateExpressionUtils.FormatSort(field.Name, sort.Direction));

		}

		// Appended last, so offset paging is deterministic even when the primary sort is absent or non-unique
		// (Skip/Take over an unordered or ambiguous set is non-deterministic). Build() requires it, which is what
		// makes this non-null and what deleted the runtime refusal that used to live here: a configuration
		// defect is not a client error, and reporting it as one hid behind clients that happened to send sortBy.
		keys.Add((config.TieBreakerSelector!, config.TieBreakerDirection == PaginateSortDirection.Desc, PaginateNullOrder.ProviderDefault));

		return (keys, tokens);

	}

	// The other half of the pair, and deliberately not the negation of the method below: EnumerableQuery is what
	// List<T>.AsQueryable() produces and the only provider whose ordering has a culture to choose and whose
	// navigation dereferences need the null-safe rewrite. A third-party synchronous provider answers false to
	// both and composes the plain tree — which is the one it can translate.
	private static bool IsInMemory(IQueryProvider provider) { return provider is EnumerableQuery; }

	/// <summary>
	///     Which of the engine's two legs this queryable takes: Entity Framework Core's translated one, or the
	///     in-memory one a plain <c>IQueryable</c> gets. A provider that is asynchronous <b>without</b> being EF
	///     Core's is neither — the engine would emit <c>EF.Functions</c> and <c>EF.Parameter</c> calls nothing can
	///     translate — so it is refused here, with a message naming the way out, rather than left to surface as an
	///     EF-internal complaint or a bare <c>NullReferenceException</c> further down.
	/// </summary>
	private static bool UseDatabaseFunctions(IQueryProvider provider) {

		// Written out in full on purpose. EntityQueryProvider is an EF internal API and EF1001 reports a `typeof`
		// or an `as` against it; the `is`-pattern form is the one the analyzer leaves alone, so do not "tidy"
		// this into a using plus a cast. Narrower than IAsyncQueryProvider, which any test double can satisfy.
		if (provider is Microsoft.EntityFrameworkCore.Query.Internal.EntityQueryProvider) return true;

		if (provider is IAsyncQueryProvider) {

			// NOT a PaginateQueryException: that type is the 400 contract, and the ASP.NET Core filters turn it
			// into a ProblemDetails whose `detail` is the message below. Nothing a caller sent can produce this —
			// it fires only for a queryable-shaped double, which is a wiring mistake on the server — so a 400
			// would blame the client for the server's configuration and hand whoever asked an internal
			// diagnostic. NotSupportedException leaves the filters alone and surfaces as a 500, which is what a
			// misconfigured server should answer.
			throw new NotSupportedException(
				"This queryable's provider is asynchronous but is not Entity Framework Core's, so the engine can neither translate "
				+ "the query nor evaluate it in memory. Test against a real EF Core provider, SQLite in-memory, rather than a "
				+ "queryable-shaped double."
			);

		}

		return false;

	}

	internal static EntityQueryRootExpression? FindRoot(Expression expression) {
		while (expression is MethodCallExpression { Arguments: [var source, ..] }) expression = source;

		return expression as EntityQueryRootExpression;
	}

	// Only a relational provider annotates its model with "Relational:" names, and the model is reached through the
	// query root. A query without an entity root (SqlQuery) exists on relational providers only.
	internal static bool IsNonRelational(Expression expression) {
		return FindRoot(expression) is { } root
			&& !root.EntityType.Model.GetRuntimeAnnotations().Any(annotation => annotation.Name.StartsWith("Relational:", StringComparison.Ordinal));
	}

	// The type mapping source is the provider's own class, or one a consumer derived from it, so its namespace names the
	// provider. A query that does not lead to one (a scalar SqlQuery, a mapped table-valued function) counts as SQL
	// Server: a missing escape hands the caller a live wildcard, while a spare one is a literal on every provider that
	// does not refuse it. It counts as SQLite too, where the second form of a value is one the database does not find.
	internal static bool MayBe(string provider, Expression expression) {

		if (FindRoot(expression) is not { EntityType.Model.ModelDependencies: { } dependencies }) return true;

		for (var type = dependencies.TypeMappingSource.GetType(); type is not null; type = type.BaseType) {
			if (type.Namespace?.Contains(provider, StringComparison.Ordinal) == true) return true;
		}

		return false;

	}

	[RequiresUnreferencedCode(AotIncompatibleMessage)]
	[RequiresDynamicCode(AotIncompatibleMessage)]
	internal static IQueryable<TEntity> ApplySorts<TEntity>(IQueryable<TEntity> query, IReadOnlyList<(LambdaExpression Selector, bool Descending, PaginateNullOrder Nulls)> sorts) {

		// Asked here rather than threaded down from Compose: sorting is resolved separately from the composed
		// query, and one of the two callers has no context object to carry. A sort key crossing a navigation
		// needs the null-safe form on the in-memory leg exactly as a filter does — ordering by a rewritten key
		// puts the missing ones where the provider puts nulls.
		//
		// Only the in-memory half is asked. The foreign-async-provider refusal used to ride along on a
		// UseDatabaseFunctions call here, which every path already makes inside Compose before reaching this
		// method, so the second call guarded nothing and its value stopped being read once the two flags were
		// separated.
		bool inMemory = IsInMemory(query.Provider);

		bool first = true;

		foreach (var (declared, descending, nulls) in sorts) {

			var selector = inMemory ? PaginateNullSafeRewriter.Rewrite(declared) : declared;

			if (nulls != PaginateNullOrder.ProviderDefault && nulls != NativeNullOrder(query.Expression, descending, inMemory)) {
				query = PaginateExpressionUtils.ApplyOrder(query, PaginateExpressionUtils.BuildNullKey(selector), nulls == PaginateNullOrder.First, first, inMemory);
				first = false;
			}

			query = PaginateExpressionUtils.ApplyOrder(query, selector, descending, first, inMemory);
			first = false;

		}

		return query;

	}

	// Where nulls go without being told, or null when the provider is not one of the four this is known for. The extra
	// key is right everywhere, but it costs the sort its index, so it is left out where it would change nothing.
	private static PaginateNullOrder? NativeNullOrder(Expression query, bool descending, bool inMemory) {

		bool highest = !inMemory && MayBe("PostgreSQL", query);
		bool lowest = inMemory || MayBe("SqlServer", query) || MayBe("Sqlite", query);
		if (highest == lowest) return null;

		return lowest == descending ? PaginateNullOrder.Last : PaginateNullOrder.First;

	}

	/// <summary>
	///     The shared front half of every path: validate, resolve the effective limit, then apply filters and search.
	///     <c>PaginateAsync</c>, <c>ApplyPaginateFilters</c>, and <c>ApplyPagination</c> all enter here, which is what
	///     keeps "what the composer shows" and "what the engine runs" from drifting apart. The sort is resolved by
	///     each caller instead of here, because only <c>ApplyPaginateFilters</c> stops short of applying it — both
	///     composers validate <c>sortBy</c>, only one orders by it.
	/// </summary>
	[RequiresUnreferencedCode(AotIncompatibleMessage)]
	[RequiresDynamicCode(AotIncompatibleMessage)]
	private static (IQueryable<TEntity> Query, int Limit, string? Search, IReadOnlyList<string> SearchBy) Compose<TEntity>(
		IQueryable<TEntity> source,
		PaginateQuery request,
		PaginateConfig<TEntity> config
	) {

		// Kept here as well as on the four entry points: the two composers are synchronous and enter through this
		// method directly, so this is where their argument validation happens. For the async entry points these
		// are defense in depth -- the eager copy up there is the one that runs.
		ArgumentNullException.ThrowIfNull(source);
		ArgumentNullException.ThrowIfNull(request);
		ArgumentNullException.ThrowIfNull(config);

		// Split around the paging checks so the published precedence — page and limit, then filters — survives a
		// binder that can now report either. Until a duplicated `filter.<field>` became reportable this channel
		// held only a binder-level page/limit parse error, which the order puts first anyway; leaving the call
		// where it was made a filter error pre-empt MaxOffsetExceeded and LimitOutOfRange for a request wrong in
		// both ways. EnsureValid is idempotent, so the second call is the one that surfaces the rest.
		//
		// Asked as "is this a paging error?", not as "is it the one non-paging code we know about". The inverse
		// reads the same today and silently gives the wrong precedence to the next non-paging code the binder
		// learns to report, with nothing failing to say so.
		bool pagingError = request.ValidationError?.Code
			is PaginateQueryError.PageOutOfRange
			or PaginateQueryError.LimitOutOfRange
			or PaginateQueryError.UnlimitedReadRequiresFirstPage
			or PaginateQueryError.MaxOffsetExceeded;

		if (pagingError) request.EnsureValid();

		// Mirrors the 'limit' guard: an out-of-range page is a caller bug, so surface it instead of clamping it away.
		if (request.Page < PaginateQuery.DefaultPage) throw new PaginateQueryException("Query parameter 'page' must be a positive integer.") { Code = PaginateQueryError.PageOutOfRange };

		int limit = PaginateExpressionUtils.ParseLimit(request, config);

		// Arithmetic only, so it costs nothing and runs before the count: a guarded deep page is refused without
		// the database being asked anything at all. Applied here rather than at the paging stage so it holds for
		// every entry point, the filtered composer included -- which already validates page and limit the same way.
		PaginateExpressionUtils.ValidateOffset(request.Page, limit, config);

		request.EnsureValid();

		var context = CreateContext(source, config);

		// Trimmed once, for the guards, the query, and the echo alike, so all three speak of the term that is actually
		// searched for: a three-space-padded "a" must not satisfy a minimum of 3. A whitespace-only term runs no
		// search, so it is absent rather than echoed back as applied.
		string? search = string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim();

		var query = ApplyFilters(source, request, config, context);
		query = ApplySearch(query, request, search, config, context, out var searchBy);

		return (query, limit, search, searchBy);

	}

	// Resolved per query, so a configuration naming its own strategy is unaffected by whatever the last
	// AddPagination callback wrote to the process-wide static -- which is how one process serves two providers.
	internal static PaginateExpressionContext CreateContext<TEntity>(IQueryable<TEntity> source, PaginateConfig<TEntity> config) {
		return new PaginateExpressionContext(
			UseDatabaseFunctions(source.Provider),
			IsInMemory(source.Provider),
			config.LikeStrategy ?? PaginateLikeDefaults.Strategy,
			config.MinSearchLength,
			config.MaxSearchLength,
			IsNonRelational(source.Expression),
			MayBe("SqlServer", source.Expression),
			MayBe("Sqlite", source.Expression)
		);
	}

	/// <summary>
	///     How many pages a caller may actually request, which is <paramref name="totalPages" /> unless the
	///     configuration caps the offset. Only the navigation uses it; <c>meta.totalPages</c> keeps reporting what
	///     the data holds, so a client can still see there is more of it than paging will reach.
	/// </summary>
	private static int NavigablePages(int totalPages, int limit, IPaginateConfig config) {

		// An unlimited read is one page and never skips, so the offset ceiling has nothing to say about it.
		if (limit == PaginateQuery.UnlimitedLimit || config.MaxOffset is not { } maxOffset) return totalPages;

		// Long arithmetic for the same reason ApplyCeiling needs it: at limit 1 a ceiling of int.MaxValue makes
		// the + 1 wrap to int.MinValue, which then wins the Math.Min -- so a ceiling meaning "no practical cap"
		// clamped navigation to one page rather than leaving it alone.
		return (int)Math.Min(totalPages, ((long)maxOffset / limit) + 1);

	}

	/// <summary>
	///     Bounds an unlimited read at <c>maxRows + 1</c> rows — one past the ceiling, so "exactly at the limit" and
	///     "over it" are distinguishable. A no-op for an ordinary paged request, which <c>ApplyPage</c> bounds.
	/// </summary>
	private static IQueryable<TEntity> ApplyCeiling<TEntity>(IQueryable<TEntity> query, int limit, IPaginateConfig config) {

		if (limit != PaginateQuery.UnlimitedLimit) return query;

		// Long arithmetic before the clamp: maxRows + 1 overflows for a ceiling at int.MaxValue, and Take with a
		// negative count returns nothing -- so an unlimited read would have answered zero rows and a zero count,
		// silently, with no exception anywhere. Clamped, the fetch is simply unbounded in practice and the
		// items.Count > maxRows check can never fire, which is the honest reading of that ceiling.
		int take = (int)Math.Min((long)config.UnlimitedMaxRows!.Value + 1, int.MaxValue);

		return query.Take(take);

	}

	private static IQueryable<TEntity> ApplyPage<TEntity>(IQueryable<TEntity> query, int page, int limit) {

		// Unlimited: one page holding everything. ValidateOffset has already refused any page but the first, and
		// the caller has bounded the read with Take(maxRows + 1) instead.
		if (limit == PaginateQuery.UnlimitedLimit) return query;

		// Skip takes an int. PaginateCoreAsync never needs the clamp — it issues no query for an offset past
		// totalItems, which is an int itself — but ApplyPagination has no count to guard it with.
		// Saturating, so a request whose page × limit exceeds int.MaxValue composes OFFSET int.MaxValue
		// rather than the true arithmetic. Both land past the end of any real table, so the rows returned are the
		// same; only the printed SQL differs from the request. Widen if a provider ever stores that many rows.
		return query.Skip((int)Math.Min(PaginateExpressionUtils.Offset(page, limit), int.MaxValue)).Take(limit);

	}

	[RequiresUnreferencedCode(AotIncompatibleMessage)]
	[RequiresDynamicCode(AotIncompatibleMessage)]
	private static IQueryable<T> AsNoTrackingIfSupported<T>(IQueryable<T> query) {
		return query.Provider is IAsyncQueryProvider && NoTracking<T>.Apply is { } apply ? apply(query) : query;
	}

	// AsNoTracking is constrained `where TEntity : class`, and the engine's element type is unconstrained, so
	// closing the method over a value type threw out of MakeGenericMethod -- an unhandled 500 from the one entry
	// point that applies no-tracking, on a queryable the other three and both composers paginate fine. The test is
	// IsValueType rather than !IsClass: an interface is not a class either, and IQueryable<ISomething> works
	// today. A value type is never change-tracked, so the absent delegate is the correct no-op rather than a
	// concession. Closed once per T by the type initializer instead of per request.
	[RequiresUnreferencedCode(AotIncompatibleMessage)]
	[RequiresDynamicCode(AotIncompatibleMessage)]
	private static class NoTracking<T> {

		public readonly static Func<IQueryable<T>, IQueryable<T>>? Apply = typeof(T).IsValueType
			? null
			: AsNoTrackingMethod.MakeGenericMethod(typeof(T)).CreateDelegate<Func<IQueryable<T>, IQueryable<T>>>();

	}

	private static Task<int> CountAsync<T>(IQueryable<T> query, CancellationToken ct) {
		if (query.Provider is IAsyncQueryProvider) return query.CountAsync(ct);

		ct.ThrowIfCancellationRequested();
		return Task.FromResult(query.Count());
	}

	// Deliberately a list, not an array. EF Core's ToArrayAsync is literally
	// `(await source.ToListAsync(ct)).ToArray()`, so asking it for an array buys a second allocation the
	// exact size of the page plus a copy, on top of the List whose backing array is already there -- and
	// past ~10 600 reference elements (85 000 / 8) both of them are LOH allocations. Every consumer of
	// this takes IReadOnlyList<T>, PaginatedResponse<T>.Items included, so the array was never the shape
	// anything needed. Do not "tidy" it back to ToArrayAsync. Named Materialize rather than ToListAsync so it
	// cannot be confused with the EF Core extension it calls one line below: that one binds by instance
	// syntax, so giving this helper a `this` parameter would turn the call into unbounded recursion.
	private static async Task<IReadOnlyList<T>> MaterializeAsync<T>(IQueryable<T> query, CancellationToken ct) {

		ct.ThrowIfCancellationRequested();

		var items = query.Provider is IAsyncQueryProvider
			? await query.ToListAsync(ct).ConfigureAwait(false)
			: query.ToList();

		// The only await in the engine with consumer code on its far side: PaginateSelectMapAsync's postMap and
		// PaginateMapAsync's projector both run over what this returns. Checking again here is what stops them
		// walking a whole page -- up to the unlimited row ceiling of one -- after the client has gone away.
		ct.ThrowIfCancellationRequested();

		return items;

	}

	extension<TEntity>(IQueryable<TEntity> source) {

		/// <summary>
		///     Paginates and projects each row to <typeparamref name="TResult" /> in SQL using an automatically built
		///     projection (entity → DTO). Use when the response is directly buildable: scalars, single nested objects,
		///     Instant→DateTimeOffset.
		/// </summary>
		[RequiresUnreferencedCode(AotIncompatibleMessage)]
		[RequiresDynamicCode(AotIncompatibleMessage)]
		public Task<PaginatedResponse<TResult>> PaginateAsync<TResult>(
			PaginateQuery request,
			PaginateConfig<TEntity> config,
			PaginateLinkContext? linkContext = null,
			CancellationToken ct = default
		) {

			// Argument errors eager, request errors faulted: these three are usage bugs, and TAP says a usage bug is
			// raised at the call rather than delivered through the returned task. They live here rather than only in
			// Compose because a fan-out that builds its tasks before awaiting them -- Select(...).ToArray() then
			// Task.WhenAll -- otherwise loses every sibling task when one of them faults late.
			ArgumentNullException.ThrowIfNull(source);
			ArgumentNullException.ThrowIfNull(request);
			ArgumentNullException.ThrowIfNull(config);

			var selector = PaginateProjectionBuilder.Build<TEntity, TResult>();

			return source.PaginateCoreAsync(request, config, (query, token) => MaterializeAsync(query.Select(selector), token), linkContext, ct);

		}

		/// <summary>
		///     Paginates and projects each row to <typeparamref name="TResult" /> using the supplied
		///     <paramref name="selector" /> as the query's <b>terminal</b> projection. Use for shapes the automatic
		///     builder cannot generate — aggregates (e.g., <c>Count</c>) and one-to-many <b>sub-collection</b>
		///     projections.
		/// </summary>
		/// <remarks>
		///     The selector is the outermost <c>Select</c>, so EF Core may evaluate non-translatable leaves of it in
		///     the shaper (client-side, over the page rows only) while everything else runs in SQL. In practice this
		///     means a single selector can freely mix sub-collections with inexpensive CLR reinterpreting such as NodaTime
		///     <c>Instant.ToDateTimeOffset()</c> (and the nullable path) — <b>including inside sub-collection items</b> —
		///     and still execute as <b>one</b> query whose <c>SELECT</c> contains only the referenced columns (unused
		///     columns, e.g., a large <c>jsonb</c>, stay out). Prefer this over <c>PaginateMapAsync</c> for such
		///     shapes: it avoids materializing the full entity.
		/// </remarks>
		[RequiresUnreferencedCode(AotIncompatibleMessage)]
		[RequiresDynamicCode(AotIncompatibleMessage)]
		public Task<PaginatedResponse<TResult>> PaginateSelectAsync<TResult>(
			PaginateQuery request,
			PaginateConfig<TEntity> config,
			Expression<Func<TEntity, TResult>> selector,
			PaginateLinkContext? linkContext = null,
			CancellationToken ct = default
		) {

			ArgumentNullException.ThrowIfNull(source);
			ArgumentNullException.ThrowIfNull(request);
			ArgumentNullException.ThrowIfNull(config);
			ArgumentNullException.ThrowIfNull(selector);

			return source.PaginateCoreAsync(request, config, (query, token) => MaterializeAsync(query.Select(selector), token), linkContext, ct);

		}

		/// <summary>
		///     Paginates, SQL-projects each row to an intermediate <typeparamref name="TProjection" /> via
		///     <paramref name="selector" />, then applies <paramref name="postMap" /> in memory over the page to
		///     produce <typeparamref name="TResult" />. Use when most of the row is SQL-translatable but a field or two
		///     needs a computation EF cannot translate (e.g., a weighted aggregate over a sub-collection with a guard or
		///     rounding): project the flat fields plus the raw ingredients, then finish them in <paramref name="postMap" />.
		/// </summary>
		/// <remarks>
		///     The <c>SELECT</c> stays as narrow as the <paramref name="selector" /> (no full-entity materialization);
		///     <paramref name="postMap" /> runs only over the current page (O(page size)). Prefer
		///     <c>PaginateSelectAsync</c> when the whole row translates, and <c>PaginateMapAsync</c> only when the
		///     response genuinely needs the loaded entity.
		/// </remarks>
		[RequiresUnreferencedCode(AotIncompatibleMessage)]
		[RequiresDynamicCode(AotIncompatibleMessage)]
		public Task<PaginatedResponse<TResult>> PaginateSelectMapAsync<TProjection, TResult>(
			PaginateQuery request,
			PaginateConfig<TEntity> config,
			Expression<Func<TEntity, TProjection>> selector,
			Func<TProjection, TResult> postMap,
			PaginateLinkContext? linkContext = null,
			CancellationToken ct = default
		) {

			ArgumentNullException.ThrowIfNull(source);
			ArgumentNullException.ThrowIfNull(request);
			ArgumentNullException.ThrowIfNull(config);
			ArgumentNullException.ThrowIfNull(selector);
			ArgumentNullException.ThrowIfNull(postMap);

			return source.PaginateCoreAsync(
				request,
				config,
				async Task<IReadOnlyList<TResult>> (query, token) => (await MaterializeAsync(query.Select(selector), token).ConfigureAwait(false)).Select(postMap).ToList(),
				linkContext,
				ct
			);

		}

		/// <summary>
		///     Paginates, then maps the <b>fully materialized</b> page entities in memory using
		///     <paramref name="projector" />. Use only when the response genuinely needs the loaded entity — computed
		///     fields or logic that cannot be expressed in a query at all.
		/// </summary>
		/// <remarks>
		///     This materializes every column of each entity (it over-fetches by design). A projection that merely
		///     combines sub-collections with NodaTime conversions does <b>not</b> need this — use
		///     <c>PaginateSelectAsync</c>, which keeps the <c>SELECT</c> narrow and applies such conversions in the
		///     shaper.
		///     On a real EF provider the page query is read with <c>AsNoTracking</c> unconditionally, which as a
		///     query-level operator applied last <b>overrides</b> an <c>AsTracking()</c> on the source: an entity the
		///     <paramref name="projector" /> reaches is not tracked and mutating it will not be persisted. The
		///     <c>Select</c> family makes no such decision — it tracks whatever entity instances its selector returns.
		/// </remarks>
		[RequiresUnreferencedCode(AotIncompatibleMessage)]
		[RequiresDynamicCode(AotIncompatibleMessage)]
		public Task<PaginatedResponse<TResult>> PaginateMapAsync<TResult>(
			PaginateQuery request,
			PaginateConfig<TEntity> config,
			Func<TEntity, TResult> projector,
			PaginateLinkContext? linkContext = null,
			CancellationToken ct = default
		) {

			ArgumentNullException.ThrowIfNull(source);
			ArgumentNullException.ThrowIfNull(request);
			ArgumentNullException.ThrowIfNull(config);
			ArgumentNullException.ThrowIfNull(projector);

			return source.PaginateCoreAsync(request, config, async Task<IReadOnlyList<TResult>> (query, token) => {
				// Read-only list path: do not track the materialized entities (avoids change-tracker pollution + snapshots).
				var entities = await MaterializeAsync(AsNoTrackingIfSupported(query), token).ConfigureAwait(false);
				return entities.Select(projector).ToList();
			}, linkContext, ct);
		}

		/// <summary>
		///     Applies the request's filters and search to the queryable and hands it back <b>unexecuted</b>, so a
		///     caller can compute something over the matching set that is not a page of it: facet counts, a
		///     <c>Sum</c>, a full export. Without this the only way to do that was to re-implement the filter
		///     translation by hand and hope the two stayed in step.
		/// </summary>
		/// <remarks>
		///     Ordering, <c>Skip</c>/<c>Take</c>, the count and the projection are <b>not</b> applied — use
		///     <c>ApplyPagination</c> for the page itself. Validation matches the real pipeline for the stages this
		///     runs, so <paramref name="request" />'s <c>page</c>, <c>limit</c>, filters, <c>searchBy</c> <b>and</b>
		///     <c>sortBy</c> are rejected here exactly as <c>PaginateAsync</c> rejects them — the two composers
		///     validate identically. The result's <see cref="PaginateComposedQuery{TEntity}.SortBy" /> reports the
		///     ordering that <i>would</i> apply, even though this query carries none.
		///     What the guards do <b>not</b> do here is bound the read: <see cref="PaginateComposedQuery{TEntity}.Query" />
		///     is the whole match set, so <c>MaxLimit</c>, <c>MaxOffset</c>, and the <c>AllowUnlimited</c> row ceiling say
		///     nothing about how many rows enumerating it returns. Bounding that — a <c>Take</c>, a streamed export, a
		///     background job — is the caller's, the same way the ceiling on <c>ApplyPagination</c>'s <c>limit=-1</c> is.
		/// </remarks>
		[RequiresUnreferencedCode(AotIncompatibleMessage)]
		[RequiresDynamicCode(AotIncompatibleMessage)]
		public PaginateComposedQuery<TEntity> ApplyPaginateFilters(PaginateQuery request, PaginateConfig<TEntity> config) {

			var (query, limit, search, searchBy) = Compose(source, request, config);

			// Resolved but not applied. It used to be skipped here because ResolveSorts could refuse a config that
			// had nothing to order by -- rejecting a facet count over a request that never wanted an order. With
			// the tie-breaker required at build time that refusal is gone, so validating sortBy costs nothing and
			// the two composers stop disagreeing about what a valid request is.
			var sorts = ResolveSorts(request, config);

			return new PaginateComposedQuery<TEntity>(query, request.Page, limit, sorts.Tokens, search, searchBy, request.Filters);

		}

		/// <summary>
		///     Composes the full page query — filters, search, ordering (tie-breaker included) and
		///     <c>Skip</c>/<c>Take</c> — and hands it back <b>unexecuted</b>, together with the request state the
		///     engine resolved for it. This is the handle to call <c>ToQueryString()</c> on: the SQL it prints is the
		///     filtering, ordering, and paging <c>PaginateAsync</c> would run for the same request, because both compose
		///     through one code path. The projection is not applied, so the <c>SELECT</c> list is the entity's.
		/// </summary>
		/// <remarks>
		///     No count is issued and no projection is added, and unlike <c>PaginateAsync</c> there is no
		///     short-circuit for a page past the last row — the composer describes what would run, it does not
		///     optimize it away. Validation is the complete one, <c>sortBy</c> included. The returned
		///     <see cref="PaginateComposedQuery{TEntity}" /> carries the effective limit, ordering, and search fields
		///     for callers assembling their own envelope.
		///     One consequence for <c>limit=-1</c>: the composed query is bounded at <c>maxRows + 1</c>, which is
		///     what <c>PaginateAsync</c> fetches so it can tell "at the ceiling" from "over it" — and the check
		///     itself is something only execution can do. So a caller executing this query is the one holding the
		///     ceiling: expect the extra row, and refuse the read when it arrives. <c>Limit</c> comes back as
		///     <see cref="PaginateQuery.UnlimitedLimit" /> rather than a row count, for the same reason — there are
		///     no items here to count.
		/// </remarks>
		[RequiresUnreferencedCode(AotIncompatibleMessage)]
		[RequiresDynamicCode(AotIncompatibleMessage)]
		public PaginateComposedQuery<TEntity> ApplyPagination(PaginateQuery request, PaginateConfig<TEntity> config) {

			var (query, limit, search, searchBy) = Compose(source, request, config);
			var sorts = ResolveSorts(request, config);

			return new PaginateComposedQuery<TEntity>(
				ApplyPage(ApplyCeiling(ApplySorts(query, sorts.Keys), limit, config), request.Page, limit),
				request.Page,
				limit,
				sorts.Tokens,
				search,
				searchBy,
				request.Filters
			);

		}

		[RequiresUnreferencedCode(AotIncompatibleMessage)]
		[RequiresDynamicCode(AotIncompatibleMessage)]
		private async Task<PaginatedResponse<TResult>> PaginateCoreAsync<TResult>(
			PaginateQuery request,
			PaginateConfig<TEntity> config,
			Func<IQueryable<TEntity>, CancellationToken, Task<IReadOnlyList<TResult>>> project,
			PaginateLinkContext? linkContext,
			CancellationToken ct
		) {

			// Before the composer, which is what makes cancellation win over request validation: an already
			// canceled caller was being answered with a 400 for a request nobody is left to read. Every other
			// .NET data API answers the token first.
			ct.ThrowIfCancellationRequested();

			var (query, limit, search, searchBy) = Compose(source, request, config);

			int page = request.Page;

			// Resolved before the count, so the documented order (page/limit, filters, search, sortBy, then SQL) holds
			// even when the request is answered by the empty short-circuit below and never reaches the database.
			var sorts = ResolveSorts(request, config);

			int totalItems;
			int totalPages;
			IReadOnlyList<TResult> items;

			if (limit == PaginateQuery.UnlimitedLimit) {

				// No count query: the fetched set is the whole match set, so counting it would ask the database the
				// same question twice. One row past the ceiling is fetched so exceeding it can be told apart from
				// landing exactly on it.
				int maxRows = config.UnlimitedMaxRows!.Value;
				items = await project(ApplyCeiling(ApplySorts(query, sorts.Keys), limit, config), ct).ConfigureAwait(false);

				if (items.Count > maxRows) {
					throw new PaginateQueryException($"The unlimited read is too large: this resource returns at most {maxRows} rows for 'limit=-1'.") { Code = PaginateQueryError.UnlimitedReadTooLarge };
				}

				totalItems = items.Count;
				totalPages = totalItems == 0 ? 0 : 1;

			} else {

				totalItems = await CountAsync(query, ct).ConfigureAwait(false);
				totalPages = totalItems == 0 ? 0 : (int)Math.Ceiling(totalItems / (double)limit);

				// Past the last row there is nothing to fetch, so the second query is never issued at all — the count
				// above is the whole cost of asking for a page that does not exist.
				items = PaginateExpressionUtils.Offset(page, limit) >= totalItems
					? []
					: await project(ApplyPage(ApplySorts(query, sorts.Keys), page, limit), ct).ConfigureAwait(false);

			}

			// itemsPerPage echoes what the page actually holds rather than the requested -1, which is not a size.
			int itemsPerPage = limit == PaginateQuery.UnlimitedLimit ? items.Count : limit;

			// totalPages stays the honest count of pages the data has; navigation reports the ones a caller may
			// actually ask for. Without this split, a config with WithMaxOffset hands out a 'next' link and a
			// hasNextPage of true for a page it then answers with 400 -- a client paging by following next walks
			// into a hard error instead of the end of the collection.
			int navigablePages = NavigablePages(totalPages, limit, config);

			var meta = new PaginatedMeta(totalItems, items.Count, itemsPerPage, totalPages, page) {
				SortBy          = sorts.Tokens,
				Search          = search,
				SearchBy        = searchBy,
				Filter          = request.Filters,
				HasPreviousPage = page > PaginateQuery.DefaultPage,
				HasNextPage     = page < navigablePages
			};

			var links = PaginateLinkBuilder.Build(linkContext, page, navigablePages);

			return new PaginatedResponse<TResult>(items, meta, links);

		}

	}

}
