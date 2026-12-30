using Janzen.Pagination.EntityFrameworkCore.Configuration;
using Janzen.Pagination.EntityFrameworkCore.Like;
using Janzen.Pagination.EntityFrameworkCore.Model;

using Microsoft.EntityFrameworkCore;

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;

namespace Janzen.Pagination.EntityFrameworkCore.Engine;

internal static class PaginateExpressionUtils {

	private readonly static MethodInfo IndexOfMethod = typeof(string).GetMethod(nameof(string.IndexOf), [typeof(string), typeof(StringComparison)])!;

	private readonly static MethodInfo StartsWithMethod = typeof(string).GetMethod(nameof(string.StartsWith), [typeof(string), typeof(StringComparison)])!;

	private readonly static MethodInfo ParameterMethod = typeof(EF).GetMethod(nameof(EF.Parameter))!;

	// Every pattern operator and every searched field parameterizes a string by construction, and closing a
	// generic method is the expensive half of this call -- so that one instantiation is resolved once here rather
	// than per criterion.
	[UnconditionalSuppressMessage(
		"Trimming",
		"IL2060",
		Justification = "The type argument is the literal typeof(string) and EF.Parameter<T> places no member requirement on T, so there is nothing for the trimmer to preserve beyond the method itself."
	)]
	[UnconditionalSuppressMessage(
		"AOT",
		"IL3050",
		Justification = "string is a reference type, so this instantiation shares the canonical code the runtime already has; no new native code is generated."
	)]
	private readonly static MethodInfo StringParameterMethod = ParameterMethod.MakeGenericMethod(typeof(string));

	private readonly static MethodInfo OrderByMethod = GetQueryableOrderMethod(nameof(Queryable.OrderBy));
	private readonly static MethodInfo OrderByDescendingMethod = GetQueryableOrderMethod(nameof(Queryable.OrderByDescending));
	private readonly static MethodInfo ThenByMethod = GetQueryableOrderMethod(nameof(Queryable.ThenBy));
	private readonly static MethodInfo ThenByDescendingMethod = GetQueryableOrderMethod(nameof(Queryable.ThenByDescending));

	/// <summary>
	///     Wraps a value expression in <see cref="EF.Parameter{T}" /> so EF Core translates it as a SQL parameter instead
	///     of an inlined literal (better plan reuse). Only valid inside EF queries.
	/// </summary>
	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public static Expression ToDatabaseParameter(Expression value) {
		return Expression.Call(value.Type == typeof(string) ? StringParameterMethod : ParameterMethod.MakeGenericMethod(value.Type), value);
	}

	// SQL Server compares a varchar column in its collation's code page, and the best-fit conversion turns each of these
	// into \, %, _, or [ after the escaping ran. The client converts to the database's code page and the server on to
	// the column's, so the list covers two conversions in a row; the tests re-derive it from .NET's own tables.
	private const string BestFitWildcards = "\u00A5\u00AF\u00BE\u00DE\u00FE\u02C9\u02CD\u0304\u0305\u0331\u0332\u066A\u2017\u2030\u20A9\u2216\u2580\u2584\u301A\uFF05\uFF3B\uFF3C\uFF3F";

	/// <summary>
	///     Escapes LIKE/ILIKE wildcard characters so user input is matched literally (used together with
	///     <c>ESCAPE '\'</c>). <c>[</c> is escaped unconditionally even though only SQL Server reads it as a range
	///     opener: PostgreSQL, SQLite, and SQL Server treat any escaped character as a literal, so one pattern
	///     serves all three. SQL Server is not run here; its part comes from its documentation.
	/// </summary>
	/// <remarks>
	///     That is a guarantee about those three, not about every provider. One pattern stays portable wherever
	///     the provider reads <c>escape + any character</c> as that character; a provider that instead requires
	///     the escape to be followed by <c>%</c>, <c>_</c>, or itself rejects an escaped <c>[</c> — Oracle raises
	///     <c>ORA-01424</c> — and one that does not support an <c>ESCAPE</c> clause at all rejects every pattern
	///     the shipped strategies build. Neither is reachable in process here, so tests cover neither.
	///     For the same reason <paramref name="mayBeSqlServer" /> limits the characters only SQL Server can turn
	///     into a wildcard to the queries that may run there; <paramref name="wildcardLookalikes" /> are the ones the
	///     strategy's own call turns into one.
	/// </remarks>
	public static string EscapeLikePattern(string value, bool mayBeSqlServer = true, string wildcardLookalikes = "") {

		// One pass, so a character that is on both lists still gets a single escape character.
		string special = $@"\%_[{(mayBeSqlServer ? BestFitWildcards : "")}{wildcardLookalikes}";
		var escaped = new StringBuilder(value.Length);

		foreach (char character in value) {
			if (special.Contains(character)) escaped.Append(PaginateLikeDefaults.EscapeCharacter);
			escaped.Append(character);
		}

		return escaped.ToString();

	}

	/// <summary>
	///     The pattern <see cref="BuildStringMatch" /> sends to the database for <paramref name="term" />: escaped and
	///     parameterized. <see langword="null" /> off EF Core, where the term itself is compared. It depends on the term
	///     alone, so a search over several fields builds it once.
	/// </summary>
	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public static Expression? BuildLikePattern(string term, bool startsWith, PaginateExpressionContext context) {

		if (!context.UseDatabaseFunctions) return null;

		string escaped = EscapeLikePattern(term, context.MayBeSqlServer, context.LikeStrategy.WildcardLookalikes);
		return ToDatabaseParameter(Expression.Constant(startsWith ? $"{escaped}%" : $"%{escaped}%"));

	}

	/// <summary>
	///     The condition <c>search</c> and the pattern operators (<c>$ilike</c>, <c>$sw</c>, <c>$contains</c>) share: the
	///     value is present and matches.
	/// </summary>
	public static BinaryExpression BuildStringMatch(Expression value, string term, bool startsWith, Expression? pattern, PaginateExpressionContext context) {

		// Two-way rather than three: there is no third construct to fall back to. A provider that is neither EF
		// Core nor EnumerableQuery cannot run EF.Functions.Like, so it takes the in-memory shape and the
		// documented contract — EF Core, or a plain IQueryable — is what says that is the supported set.
		return Expression.AndAlso(
			Expression.NotEqual(value, Expression.Constant(null, value.Type)),
			pattern is null ? BuildInMemoryStringMatchExpression(value, term, startsWith) : context.LikeStrategy.BuildLike(value, pattern)
		);

	}

	private static Expression BuildInMemoryStringMatchExpression(Expression valueExpression, string value, bool startsWith) {

		return startsWith
			? Expression.Call(valueExpression, StartsWithMethod, Expression.Constant(value), Expression.Constant(StringComparison.OrdinalIgnoreCase))
			: Expression.GreaterThanOrEqual(
				Expression.Call(valueExpression, IndexOfMethod, Expression.Constant(value), Expression.Constant(StringComparison.OrdinalIgnoreCase)),
				Expression.Constant(0, typeof(int))
			);

	}

	/// <summary>Whether <paramref name="member" /> is declared as able to hold null. A reference type from code without nullable annotations counts as able.</summary>
	public static bool CanBeNull(Type type, MemberInfo member) {

		if (type.GetNullableUnderlyingType() is not null) return true;
		if (type.IsValueType) return false;

		var context = new NullabilityInfoContext();

		return member switch {
			PropertyInfo property => context.Create(property).ReadState != NullabilityState.NotNull,
			FieldInfo field => context.Create(field).ReadState != NullabilityState.NotNull,
			_ => true
		};

	}

	/// <summary>The value as a type that can be compared with null, for a value type that is null only in SQL.</summary>
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public static Expression LiftToNullable(Expression value) {
		return value.Type.IsValueType && value.Type.GetNullableUnderlyingType() is null ? Expression.Convert(value, typeof(Nullable<>).MakeGenericType(value.Type)) : value;
	}

	/// <summary>
	///     The ordering key that separates the rows without a value: ascending puts them last, descending first. Always this
	///     one shape, because an index has to be declared over the same expression to serve it.
	/// </summary>
	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public static LambdaExpression BuildNullKey(LambdaExpression selector) {
		var value = LiftToNullable(selector.Body);

		return Expression.Lambda(Expression.Equal(value, Expression.Constant(null, value.Type)), selector.Parameters);
	}

	/// <summary>
	///     Applies one ordering key. A <c>string</c> key on the in-memory leg is ordered with
	///     <see cref="StringComparer.InvariantCulture" />, because <c>Comparer&lt;string&gt;.Default</c> reads
	///     <see cref="CultureInfo.CurrentCulture" /> — so the page order would follow the host's own culture, and
	///     an app that opts into request localization would make it follow the caller's query string, cookie or
	///     <c>Accept-Language</c> header instead. On a relational provider the comparer is the column's collation,
	///     and there is nothing here to choose.
	/// </summary>
	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public static IQueryable<TEntity> ApplyOrder<TEntity>(IQueryable<TEntity> query, LambdaExpression selector, bool descending, bool first, bool inMemory) {

		// `inMemory`, not "not EF Core". The three-argument overload carries an IComparer constant into the
		// tree, and almost no relational LINQ provider translates it, so selecting it for every non-EF
		// provider turned a working string sort into a NotSupportedException on a synchronous provider that
		// never asked for a culture. The caller answers this from `Provider is EnumerableQuery` — the one
		// leg whose ordering has a culture to choose.
		if (inMemory && selector.Body.Type == typeof(string)) {

			// Rebuilt rather than cast: the null-safe rewriter returns a LambdaExpression whose delegate type is
			// inferred, and only this form is guaranteed to be the one the overload wants.
			var key = Expression.Lambda<Func<TEntity, string>>(selector.Body, selector.Parameters);
			var comparer = StringComparer.InvariantCulture;

			// first == false means an OrderBy already ran, so the cast holds.
			return (first, descending) switch {
				(true, true) => query.OrderByDescending(key, comparer),
				(true, false) => query.OrderBy(key, comparer),
				(false, true) => ((IOrderedQueryable<TEntity>)query).ThenByDescending(key, comparer),
				(false, false) => ((IOrderedQueryable<TEntity>)query).ThenBy(key, comparer)
			};

		}

		var openMethod = (first, descending) switch {
			(true, true) => OrderByDescendingMethod,
			(true, false) => OrderByMethod,
			(false, true) => ThenByDescendingMethod,
			(false, false) => ThenByMethod
		};

		var method = openMethod.MakeGenericMethod(typeof(TEntity), selector.Body.Type);

		// Queryable.OrderBy's own body, reached without invoking it reflectively. MethodInfo.Invoke boxes its
		// arguments into an array and wraps whatever the provider throws in a TargetInvocationException, so a
		// caller's catch clause for the real exception never fired and the top log line named nothing. The node
		// built here is the one the typed overload builds, which is what keeps the composed SQL unchanged.
		return query.Provider.CreateQuery<TEntity>(Expression.Call(method, query.Expression, Expression.Quote(selector)));

	}

	/// <summary>
	///     The effective page size, or <see cref="PaginateQuery.UnlimitedLimit" /> when the caller asked for every
	///     row and the configuration allows it. Everything downstream treats that value as "no Skip, no Take".
	/// </summary>
	public static int ParseLimit(PaginateQuery request, IPaginateConfig config) {

		if (!request.Limit.HasValue) return config.DefaultLimit;

		int limit = request.Limit.Value;

		// Only the exact literal, and only where the resource opted in. -2 and 0 stay a 400 either way, so the
		// message names the ordinary range rather than advertising a mode this resource may not have.
		if (limit == PaginateQuery.UnlimitedLimit && config.UnlimitedMaxRows is not null) return limit;

		if (limit < 1 || limit > config.MaxLimit) {
			throw new PaginateQueryException($"Query parameter 'limit' must be between 1 and {config.MaxLimit}.") { Code = PaginateQueryError.LimitOutOfRange };
		}

		return limit;

	}

	/// <summary>
	///     Rejects a page whose offset exceeds the configured ceiling, and an unlimited request for any page but the
	///     first. Pure arithmetic, so it runs before anything is counted or fetched.
	/// </summary>
	public static void ValidateOffset(int page, int limit, IPaginateConfig config) {

		if (limit == PaginateQuery.UnlimitedLimit) {
			// Pages of an unbounded set are meaningless: there is exactly one.
			if (page != PaginateQuery.DefaultPage) throw new PaginateQueryException("Query parameter 'page' must be 1 when 'limit' is -1.") { Code = PaginateQueryError.UnlimitedReadRequiresFirstPage };

			return;
		}

		if (config.MaxOffset is not { } maxOffset) return;

		if (Offset(page, limit) > maxOffset) {
			throw new PaginateQueryException($"Query parameter 'page' exceeds the allowed offset for this resource: at most {maxOffset} rows may be skipped.") { Code = PaginateQueryError.MaxOffsetExceeded };
		}

	}

	/// <summary>How many rows <paramref name="page" /> skips. Long arithmetic, so a very large page cannot overflow into a small number.</summary>
	public static long Offset(int page, int limit) { return (long)(page - 1) * limit; }

	/// <summary>One sort in wire form, the opposite of <see cref="ParseSort" />.</summary>
	public static string FormatSort(string field, PaginateSortDirection direction) { return $"{field}:{FormatDirection(direction)}"; }

	// Apart from FormatSort because the released Janzen.Pagination.AspNetCore calls it, and that package accepts any
	// newer version of this one.
	public static string FormatDirection(PaginateSortDirection direction) { return direction == PaginateSortDirection.Desc ? "DESC" : "ASC"; }

	public static PaginateSort ParseSort(string value) {

		string[] parts = value.Split(':', 2, StringSplitOptions.TrimEntries);
		if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0])) throw new PaginateQueryException($"Sort value '{value}' must use the format 'field:ASC' or 'field:DESC'.") { Code = PaginateQueryError.SortValueMalformed };

		var direction = parts[1].ToUpperInvariant() switch {
			"ASC" => PaginateSortDirection.Asc,
			"DESC" => PaginateSortDirection.Desc,
			_ => throw new PaginateQueryException($"Sort direction '{parts[1]}' is not supported.") { Code = PaginateQueryError.SortDirectionUnknown }
		};

		return new PaginateSort(parts[0], direction);

	}

	/// <summary>
	///     Resolves a method overload by name and parameter count; <c>Single</c> guards against ambiguous matches.
	///     Takes the overload set rather than the declaring <see cref="Type" /> so every caller keeps its
	///     <c>typeof(X).GetMethods()</c> literal: trim analysis reads that form and preserves exactly those methods,
	///     where a <see cref="Type" /> arriving through a parameter can only be answered by annotating it, which
	///     would demand every public method of the framework type — several of which are themselves trim-unsafe.
	/// </summary>
	public static MethodInfo GetMethodByParameterCount(MethodInfo[] methods, string name, int parameterCount) {
		return methods.Single(method => method.Name == name && method.GetParameters().Length == parameterCount);
	}

	// The enumeration is metadata only: four overloads are picked out by name and parameter count, and none of
	// the RequiresUnreferencedCode members Queryable also declares (AsQueryable, chiefly) is ever called from
	// here. Preserving the overload set is what the lookup needs and all it needs.
	[UnconditionalSuppressMessage(
		"Trimming",
		"IL2026",
		Justification = "Queryable's public methods are enumerated to resolve four ordering overloads by name; the trim-unsafe members the enumeration also preserves are never invoked."
	)]
	private static MethodInfo GetQueryableOrderMethod(string name) { return GetMethodByParameterCount(typeof(Queryable).GetMethods(), name, 2); }

}
