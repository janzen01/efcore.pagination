using Janzen.Pagination.EntityFrameworkCore.Configuration;
using Janzen.Pagination.EntityFrameworkCore.Model;

using Microsoft.EntityFrameworkCore;

using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace Janzen.Pagination.EntityFrameworkCore.Engine;

/// <summary>Internal marker for field types carrying optional per-field metadata: a <see cref="PaginateBadge" />, a description, and a <c>When</c> condition (<c>null</c> = unconditional; the field is enabled unless the condition is <c>false</c>).</summary>
internal interface IPaginateFieldTarget {
	PaginateBadge? Badge { get; set; }
	bool? Condition { get; set; }
	string? Description { get; set; }
}

internal sealed record PaginateSortField(string Name, LambdaExpression Selector, Type Type) : IPaginateFieldTarget {
	// These settable auto-props join the record's synthesized equality, but these field records are only ever
	// stored as FrozenDictionary values and never compared — harmless. Not worth converting to a class.
	public PaginateBadge? Badge { get; set; }
	public bool? Condition { get; set; }
	public string? Description { get; set; }
	public PaginateNullOrder? NullOrder { get; set; }

	/// <summary>
	///     Whether the database can have a null for this key: the value is nullable, or a member on the way to it is. The
	///     price of a parent that may be missing is null in SQL, even where it is an <c>int</c> in C#.
	/// </summary>
	public bool CanBeNull() { return CanBeNull(Selector.Body); }

	private static bool CanBeNull(Expression expression) {

		if (expression.Type.GetNullableUnderlyingType() is not null) return true;

		return expression switch {
			MemberExpression member => PaginateExpressionUtils.CanBeNull(member.Type, member.Member) || (member.Expression is not null && CanBeNull(member.Expression)),
			ParameterExpression => false,
			// A cast to a derived type is null on the rows of every other one.
			UnaryExpression { NodeType: ExpressionType.Convert } convert when convert.Type.IsValueType || convert.Type.IsAssignableFrom(convert.Operand.Type) => CanBeNull(convert.Operand),
			_ => !expression.Type.IsValueType
		};

	}
}

[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
internal abstract class PaginateFilterField(
	string name,
	Type type,
	IReadOnlySet<PaginateFilterOperator> operators
) : IPaginateFieldTarget {

	/// <summary>The operators of a field that knows only whether a value is the one asked for.</summary>
	public readonly static IReadOnlySet<PaginateFilterOperator> EqualityOnly = FrozenSet.Create(PaginateFilterOperator.Eq);

	public PaginateBadge? Badge { get; set; }
	public bool? Condition { get; set; }
	public string? Description { get; set; }

	private readonly static MethodInfo EnumerableContainsMethod =
		PaginateExpressionUtils.GetMethodByParameterCount(typeof(Enumerable).GetMethods(), nameof(Enumerable.Contains), 2);

	private readonly static MethodInfo ObjectEqualsMethod = typeof(object).GetMethod(nameof(Equals), [typeof(object)])!;

	private readonly static MethodInfo NullSafeEqualsMethod = typeof(object).GetMethod(nameof(Equals), [typeof(object), typeof(object)])!;

	// The range branch below is reached for exactly two types, so these are two process constants rather than a
	// per-criterion name lookup.
	private readonly static MethodInfo StringCompareToMethod = typeof(string).GetMethod(nameof(IComparable.CompareTo), [typeof(string)])!;

	private readonly static MethodInfo GuidCompareToMethod = typeof(Guid).GetMethod(nameof(IComparable.CompareTo), [typeof(Guid)])!;

	private readonly static MethodInfo StringCompareInvariantMethod =
		typeof(string).GetMethod(nameof(string.Compare), [typeof(string), typeof(string), typeof(StringComparison)])!;

	public string Name { get; } = name;

	public Type Type { get; } = type.GetNullableUnderlyingType() ?? type;

	public Type ExpressionType { get; } = type;

	// What `$contains` iterates over, resolved from the declared type at Build() rather than by walking the
	// interface list on every criterion — it is fixed for the life of the configuration.
	internal Type? ElementType { get; } = GetEnumerableElementType(type);

	public IReadOnlySet<PaginateFilterOperator> Operators { get; } = operators;

	/// <summary>The time zone whose whole day a bare date stands for, or <see langword="null" /> while a bare date is the midnight, or the error, its type makes of it.</summary>
	public TimeZoneInfo? WholeDayZone { get; private set; }

	// How the start of a day is written for the field's own parser: "Z" where the type is a moment, nothing where it is a local time.
	private string _dayStartSuffix = string.Empty;

	public abstract Expression BuildExpression(ParameterExpression entity, PaginateFilterCriterion criterion, PaginateExpressionContext context, int maxFilterValues);

	/// <summary>
	///     The shortest value the field takes with every operator, given the configured minimum of a search term, or
	///     <see langword="null" /> where only the pattern operators measure one.
	/// </summary>
	public virtual int? GetMinValueLength(int minSearchLength) { return null; }

	/// <summary>
	///     Whether the engine can build <paramref name="filterOperator" /> for this field, asked once at
	///     <c>Build()</c> so an operator list the type cannot carry is a configuration error rather than a 400 on
	///     every request. An operator with no arm has no type precondition to check.
	/// <para>
	///     Two of the three arms mirror their runtime guard exactly. The comparison arm does not, deliberately:
	///     it asks <c>CanCompare</c>, the same <i>range</i> question
	///     <see cref="Model.PaginateFilterOperators" /> asks when deriving an operator set, which wants all four
	///     relational factories — while <c>BuildComparison</c>'s own guard needs only the one being built. So a
	///     type declaring <c>&lt;</c> and <c>&gt;</c> without <c>&lt;=</c> and <c>&gt;=</c> — legal C#, since the
	///     compiler pairs each operator only with its own opposite — can still build <c>$gt</c> at runtime and is
	///     nevertheless refused here. That is the intended reading of "ordered": all four or none, so a shorthand
	///     field and an explicit one answer alike.
	/// </para>
	/// </summary>
	internal bool Supports(PaginateFilterOperator filterOperator) {

		return filterOperator switch {
			PaginateFilterOperator.LessThan or PaginateFilterOperator.LessThanOrEqual
				or PaginateFilterOperator.GreaterThan or PaginateFilterOperator.GreaterThanOrEqual
				or PaginateFilterOperator.Between => CanCompare(Type),
			PaginateFilterOperator.ILike or PaginateFilterOperator.StartsWith => Type == typeof(string),
			PaginateFilterOperator.Contains => Type == typeof(string) || ElementType is not null,
			_ => true
		};

	}

	/// <summary>
	///     Whether <c>BuildComparison</c> can express a range over <paramref name="type" />, and the one place that
	///     question is answered — <see cref="PaginateFilterOperators" /> asks it too, when deciding whether a
	///     registered simple type joins the range row. The branches are the builder's own: enums compare on their
	///     underlying integral value, <see langword="string" /> and <see cref="Guid" /> reach a <c>CompareTo</c>
	///     stand-in, and every other type has to carry the relational operators itself. Probing all four through the
	///     expression factory is what keeps this answer and the builder's from drifting: nothing obliges a type to
	///     declare the four together, and the integral primitives declare none of them at all.
	/// </summary>
	internal static bool CanCompare(Type type) {

		var core = type.GetNullableUnderlyingType() ?? type;

		if (core.IsEnum || core == typeof(string) || core == typeof(Guid)) return true;

		var operand = Expression.Default(core);

		try {
			_ = Expression.GreaterThan(operand, operand);
			_ = Expression.GreaterThanOrEqual(operand, operand);
			_ = Expression.LessThan(operand, operand);
			_ = Expression.LessThanOrEqual(operand, operand);
		} catch (InvalidOperationException) {
			return false;
		}

		return true;

	}

	/// <summary>
	///     Makes a bare date stand for its whole day in <paramref name="zone" />. The start of a day reaches the comparison as
	///     text the field's own parser reads, so a type an add-on registered works like a built-in one. The parser is asked
	///     here which text it takes, so a field that holds no time is a configuration error rather than a 400 on every date.
	/// </summary>
	internal virtual void UseWholeDays(TimeZoneInfo zone) {

		_dayStartSuffix = (Type == typeof(string) || !CanCompare(Type) ? null : new[] { "Z", string.Empty }.FirstOrDefault(IsRead))
			?? throw new InvalidOperationException($"WholeDays needs a field that holds a date with a time and can be compared; '{Name}' is of type '{Type.Name}'. A type an add-on or a parser of your own supports (UseNodaTime, RegisterValueParser) has to be registered before the configuration is built.");
		WholeDayZone = zone;

		bool IsRead(string suffix) {
			try {
				return PaginateValueConverter.Convert("2000-01-01T00:00:00" + suffix, Type, Name) is not null;
			} catch (PaginateQueryException) {
				return false;
			}
		}

	}

	/// <summary>
	///     How many days <paramref name="criterion" /> adds to the query as conditions of their own. Only <c>$in</c> takes
	///     more than two, and its other values travel in one parameter.
	/// </summary>
	internal int CountDays(PaginateFilterCriterion criterion) {
		return WholeDayZone is null || criterion.Operator != PaginateFilterOperator.In ? 0 : criterion.Value.Split(',').Count(value => ReadWholeDay(value) is not null);
	}

	protected Expression BuildOperatorExpression(Expression valueExpression, PaginateFilterCriterion criterion, PaginateExpressionContext context, int maxFilterValues) {

		RequireGranted(criterion.Operator);

		var expression = criterion.Operator switch {
			PaginateFilterOperator.Eq => BuildEqualityExpression(valueExpression, criterion.Value, context),
			PaginateFilterOperator.In => BuildInExpression(valueExpression, criterion.Value, context, maxFilterValues),
			PaginateFilterOperator.Null => BuildNullExpression(valueExpression),
			PaginateFilterOperator.ILike => BuildStringPatternExpression(valueExpression, criterion.Value, false, context),
			PaginateFilterOperator.StartsWith => BuildStringPatternExpression(valueExpression, criterion.Value, true, context),
			PaginateFilterOperator.Contains => BuildContainsExpression(valueExpression, criterion.Value, context, maxFilterValues),
			PaginateFilterOperator.LessThan or PaginateFilterOperator.LessThanOrEqual
				or PaginateFilterOperator.GreaterThan or PaginateFilterOperator.GreaterThanOrEqual => BuildComparison(valueExpression, criterion.Value, criterion.Operator, context),
			PaginateFilterOperator.Between => BuildBetweenExpression(valueExpression, criterion.Value, context, maxFilterValues),
			_ => throw new PaginateQueryException($"Filter operator '{criterion.Operator}' is not supported.") { Code = PaginateQueryError.FilterOperatorUnsupported }
		};

		return criterion.Not ? Expression.Not(expression) : expression;

	}

	protected void RequireGranted(PaginateFilterOperator filterOperator) {
		if (!Operators.Contains(filterOperator)) {
			throw new PaginateQueryException($"Filter '{Name}' does not support operator '{PaginateFilterParser.GetOperatorToken(filterOperator)}'.") { Code = PaginateQueryError.FilterOperatorNotAllowed };
		}
	}

	/// <summary>
	///     Builds the <c>$eq</c> predicate. A value can parse cleanly and still have no operator for the factory to
	///     use: a plain <c>struct</c> registered through <c>PaginateTypeSupport</c> declares no <c>op_Equality</c>,
	///     and <see cref="Expression.Equal(Expression, Expression)" /> answers that with an
	///     <see cref="InvalidOperationException" />. Such a type is compared through <see cref="object.Equals(object)" />
	///     instead, which every type has and which EF Core translates to the same <c>col = @p</c>. For a class without
	///     one the factory compares references, which no parsed value passes, so in memory it takes the same way.
	/// </summary>
	private Expression BuildEqualityExpression(Expression valueExpression, string value, PaginateExpressionContext context) {

		if (ReadWholeDay(value) is not null) return BuildRange(valueExpression, value, value, context);

		if (IsWrittenTwoWays(valueExpression.Type, context)) return BuildMembership(valueExpression, [value], context);

		var constant = ConvertValue(value, valueExpression.Type, context);

		try {

			var equal = Expression.Equal(valueExpression, constant);
			bool comparesReferences = equal.Method is null && !valueExpression.Type.IsValueType;

			return context.InMemory && comparesReferences ? Expression.Call(NullSafeEqualsMethod, valueExpression, constant) : equal;

		} catch (InvalidOperationException) {
			return Expression.Call(valueExpression, ObjectEqualsMethod, Expression.Convert(constant, typeof(object)));
		}

	}

	/// <summary>
	///     Whether the value is null. The decision uses the <b>declared</b> type rather than the expression's,
	///     because the in-memory leg lifts a value-typed member reached through a navigation to
	///     <see cref="Nullable{T}" /> so it can yield null instead of throwing. Reading the lifted type here
	///     would make <c>$null</c> match a row with no parent in memory while the relational leg — which never
	///     lifts and answers this from the declared type — matched none, and the two legs must agree. A field
	///     declared non-nullable therefore reports "no row is null" on both, nested or not.
	/// </summary>
	private Expression BuildNullExpression(Expression valueExpression) {
		if (ExpressionType.GetNullableUnderlyingType() is null && ExpressionType.IsValueType) return Expression.Constant(false);

		return Expression.Equal(valueExpression, Expression.Constant(null, valueExpression.Type));
	}

	private Expression BuildInExpression(Expression valueExpression, string value, PaginateExpressionContext context, int maxFilterValues) {

		string[] values = SplitValueList(value, maxFilterValues);
		if (values.Length == 0) throw new PaginateQueryException($"Filter '{Name}' requires at least one '$in' value.") { Code = PaginateQueryError.FilterValueCountInvalid };

		// A day is a range, so it cannot join the list the other values are sent in.
		string[] moments = [.. values.Where(item => ReadWholeDay(item) is null)];
		if (moments.Length == values.Length) return BuildMembership(valueExpression, values, context);

		var days = values.Except(moments).Select(Expression (day) => BuildRange(valueExpression, day, day, context));
		return JoinBalanced(moments.Length == 0 ? days : days.Append(BuildMembership(valueExpression, moments, context)), Expression.OrElse);

	}

	/// <summary>
	///     Whether the value is one of <paramref name="values" />, sent as one parameter that holds the whole list. A type
	///     <see cref="IsWrittenTwoWays" /> names is compared with a parameter per value as well.
	/// </summary>
	private Expression BuildMembership(Expression valueExpression, string[] values, PaginateExpressionContext context) {

		var valueType = valueExpression.Type;
		var containsMethod = EnumerableContainsMethod.MakeGenericMethod(valueType);

		var converted = Array.CreateInstance(valueType, values.Length);
		for (int i = 0; i < values.Length; i++) converted.SetValue(ConvertRawValue(values[i], valueType, context), i);

		var inList = Expression.Call(containsMethod, ToConstant(converted, converted.GetType(), context), valueExpression);
		if (!IsWrittenTwoWays(valueType, context)) return inList;

		var each = converted.Cast<object?>().Select(item => ToConstant(item, valueType, context));
		return Expression.OrElse(Expression.Call(containsMethod, Expression.NewArrayInit(valueType, each), valueExpression), inList);

	}

	private BinaryExpression BuildBetweenExpression(Expression valueExpression, string value, PaginateExpressionContext context, int maxFilterValues) {

		string[] values = SplitValueList(value, maxFilterValues);
		if (values.Length != 2) throw new PaginateQueryException($"Filter '{Name}' requires exactly two '$btw' values.") { Code = PaginateQueryError.FilterValueCountInvalid };

		return BuildRange(valueExpression, values[0], values[1], context);

	}

	private BinaryExpression BuildRange(Expression valueExpression, string from, string to, PaginateExpressionContext context) {
		return Expression.AndAlso(
			BuildComparison(valueExpression, from, PaginateFilterOperator.GreaterThanOrEqual, context),
			BuildComparison(valueExpression, to, PaginateFilterOperator.LessThanOrEqual, context)
		);
	}

	/// <summary>The day a value stands for on a whole-day field, or <see langword="null" /> for any other value or field. Padding is allowed because the timestamp formats allow it.</summary>
	private DateOnly? ReadWholeDay(string value) {
		return WholeDayZone is not null && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var day) ? day : null;
	}

	/// <summary>
	///     Compares with a whole day, which is the range from its start up to the start of the next one. Both ends are plain
	///     comparisons with the field, so an index on it can serve them. The first and the last date there is have no neighbor and
	///     stand for "no limit", which is what callers send them for.
	/// </summary>
	private Expression BuildDayComparison(Expression valueExpression, DateOnly day, PaginateFilterOperator filterOperator, PaginateExpressionContext context) {

		return filterOperator switch {
			PaginateFilterOperator.GreaterThanOrEqual => From(day),
			PaginateFilterOperator.LessThanOrEqual => Through(day),
			PaginateFilterOperator.GreaterThan => day == DateOnly.MaxValue ? Expression.Constant(false) : From(day.AddDays(1)),
			_ => day == DateOnly.MinValue ? Expression.Constant(false) : Through(day.AddDays(-1))
		};

		Expression From(DateOnly first) => first == DateOnly.MinValue ? HasValue(valueExpression) : Expression.GreaterThanOrEqual(valueExpression, StartOf(first));

		Expression Through(DateOnly last) => last == DateOnly.MaxValue ? HasValue(valueExpression) : Expression.LessThan(valueExpression, StartOf(last.AddDays(1)));

		Expression StartOf(DateOnly date) => ConvertValue(FormatDayStart(date), valueExpression.Type, context);

	}

	/// <summary>
	///     The first moment of <paramref name="day" /> in the field's zone. <c>TimeZoneInfo.ConvertTimeToUtc</c> cannot say it:
	///     it throws where the clock skips midnight, and where midnight comes twice it takes the later one.
	/// </summary>
	private string FormatDayStart(DateOnly day) {

		var start = day.ToDateTime(TimeOnly.MinValue);

		if (_dayStartSuffix.Length > 0) {
			while (WholeDayZone!.IsInvalidTime(start)) start = start.AddMinutes(1);
			start -= WholeDayZone.IsAmbiguousTime(start) ? WholeDayZone.GetAmbiguousTimeOffsets(start).Max() : WholeDayZone.GetUtcOffset(start);
		}

		return start.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + _dayStartSuffix;

	}

	/// <summary>
	///     Whether there is a value to compare. A value-typed member is asked through <see cref="Nullable{T}" />, because
	///     behind a navigation it is null on a database for a row without a parent.
	/// </summary>
	private static BinaryExpression HasValue(Expression valueExpression) {
		var value = PaginateExpressionUtils.LiftToNullable(valueExpression);

		return Expression.NotEqual(value, Expression.Constant(null, value.Type));
	}

	/// <summary>Joined as a balanced tree, because a chain nests one level deeper per condition and a long list then overflows the stack.</summary>
	private static Expression JoinBalanced(IEnumerable<Expression> conditions, Func<Expression, Expression, BinaryExpression> join) {
		Expression[] joined = [.. conditions];
		while (joined.Length > 1) joined = [.. joined.Chunk(2).Select(pair => pair.Length == 1 ? pair[0] : join(pair[0], pair[1]))];

		return joined[0];
	}

	/// <summary>
	///     Builds one range comparison. The expression factories define no relational operator for enums, strings or
	///     <see cref="Guid" />, so each gets a translatable stand-in rather than the build-time exception that used to
	///     escape as a 500 for a request the field's own operator allowlist had permitted.
	/// </summary>
	private Expression BuildComparison(Expression valueExpression, string value, PaginateFilterOperator filterOperator, PaginateExpressionContext context) {

		if (ReadWholeDay(value) is { } day) return BuildDayComparison(valueExpression, day, filterOperator, context);

		Func<Expression, Expression, BinaryExpression> comparison = filterOperator switch {
			PaginateFilterOperator.LessThan => Expression.LessThan,
			PaginateFilterOperator.LessThanOrEqual => Expression.LessThanOrEqual,
			PaginateFilterOperator.GreaterThan => Expression.GreaterThan,
			_ => Expression.GreaterThanOrEqual
		};

		// Numbers, dates, and add-on types that define their own operators (NodaTime's Instant, LocalDate) go straight
		// through; only the three families below need help.
		if (!Type.IsEnum && Type != typeof(string) && Type != typeof(Guid)) {

			var constant = ConvertValue(value, valueExpression.Type, context);

			try {
				return comparison(valueExpression, constant);
			} catch (InvalidOperationException exception) {
				// Unreachable through a configuration since Build() refuses the pair, and kept as the backstop it
				// now is: bool, and anything registered through PaginateTypeSupport without operators of its own.
				throw new PaginateQueryException($"Filter '{Name}' does not support comparison operators for type '{Type.Name}'.", exception) { Code = PaginateQueryError.FilterOperatorTypeMismatch };
			}

		}

		// Unwrapping the nullable keeps both stand-ins working on the underlying value; the null guard below restores
		// the "a NULL row does not match" behavior a lifted operator would have given for free.
		var operand = valueExpression.Type.GetNullableUnderlyingType() is null
			? valueExpression
			: Expression.Property(valueExpression, "Value");

		Expression compare;

		if (Type.IsEnum) {

			// Compare on the underlying integral type, which is also what the column stores unless the model maps the
			// enum to text. EF Core then drops the conversion and compares the text, so the order is alphabetical;
			// nothing here can see the mapping, so the reference says it instead.
			var underlying = Enum.GetUnderlyingType(Type);
			object? ordinal = Convert.ChangeType(ConvertRawValue(value, Type, context), underlying, CultureInfo.InvariantCulture);

			compare = comparison(Expression.Convert(operand, underlying), ToConstant(ordinal, underlying, context));

		} else {

			// On a relational provider CompareTo translates to a plain SQL comparison, so the ordering is the
			// database's — collation for strings, byte order for Guids. In memory the call really runs, and
			// String.CompareTo reads CultureInfo.CurrentCulture: the same rows and the same filter answer
			// differently depending on the host's culture, so a Swedish deployment disagrees with an American one.
			// An app that opts into request localization -- UseRequestLocalization, which is NOT in the default
			// pipeline -- moves that per caller, from the query string, a cookie or Accept-Language. That arm
			// compares invariantly instead. Guid has no culture to read, so it is the same call on both legs.
			var target = ConvertValue(value, Type, context);

			compare = comparison(
				Type == typeof(string) && context.InMemory
					? Expression.Call(StringCompareInvariantMethod, operand, target, Expression.Constant(StringComparison.InvariantCulture))
					: Expression.Call(operand, Type == typeof(string) ? StringCompareToMethod : GuidCompareToMethod, target),
				Expression.Constant(0)
			);

		}

		// Mirrors the pattern operators: SQL already yields false for NULL, the in-memory provider would throw.
		return valueExpression.Type.IsValueType && valueExpression.Type.GetNullableUnderlyingType() is null
			? compare
			: Expression.AndAlso(Expression.NotEqual(valueExpression, Expression.Constant(null, valueExpression.Type)), compare);

	}

	private Expression BuildContainsExpression(Expression valueExpression, string value, PaginateExpressionContext context, int maxFilterValues) {

		if (Type == typeof(string)) return BuildStringPatternExpression(valueExpression, value, false, context);

		// The in-memory leg rewrites the selector into its null-safe form first, which lifts a value-typed member
		// to Nullable<T>; the walk stays for that one case so a precomputed type can never answer for a shape it
		// was not derived from.
		var elementType = valueExpression.Type == ExpressionType ? ElementType : GetEnumerableElementType(valueExpression.Type);
		if (elementType is null) throw new PaginateQueryException($"Filter '{Name}' supports '$contains' only for string or collection fields.") { Code = PaginateQueryError.FilterOperatorTypeMismatch };

		string[] values = SplitValueList(value, maxFilterValues);
		if (values.Length == 0) throw new PaginateQueryException($"Filter '{Name}' requires at least one '$contains' value.") { Code = PaginateQueryError.FilterValueCountInvalid };

		var enumerableType = typeof(IEnumerable<>).MakeGenericType(elementType);
		var collectionExpression = valueExpression.Type == enumerableType
			? valueExpression
			: Expression.Convert(valueExpression, enumerableType);

		var containsMethod = EnumerableContainsMethod.MakeGenericMethod(elementType);

		// A repeated value would be evaluated again and change nothing. Compared after parsing, so 1 and 01 are one value, and by
		// text as well, because equal values can be stored differently: SQLite keeps the decimals 1.0 and 1.00 apart.
		var distinct = values.Select(item => ConvertRawValue(item, elementType, context)).DistinctBy(item => (item, item?.ToString()));

		var all = JoinBalanced(distinct.Select(item => Expression.Call(containsMethod, collectionExpression, ToConstant(item, elementType, context))), Expression.AndAlso);

		if (!valueExpression.Type.IsValueType || valueExpression.Type.GetNullableUnderlyingType() is not null) {
			all = Expression.AndAlso(
				Expression.NotEqual(valueExpression, Expression.Constant(null, valueExpression.Type)),
				all
			);
		}

		return all;

	}

	/// <summary>
	///     Builds the <c>$ilike</c> / <c>$sw</c> / <c>$contains</c> predicate on a string field and applies the same
	///     two length guards the search term passes. They emit the identical <c>LIKE '%…%'</c>, so a guard on only
	///     one of the two paths to it reads as protection the resource does not have — a zero-length value escaped
	///     to the empty string, emitted <c>%%</c>, and matched every non-NULL row. The value is measured as sent,
	///     because a filter value is never trimmed: the padding is part of the pattern the database is asked for.
	/// </summary>
	private BinaryExpression BuildStringPatternExpression(Expression valueExpression, string value, bool startsWith, PaginateExpressionContext context) {

		if (Type != typeof(string)) throw new PaginateQueryException($"Filter '{Name}' supports string pattern operators only for string fields.") { Code = PaginateQueryError.FilterOperatorTypeMismatch };

		RequireLength(value, context.MinSearchLength, context.MaxSearchLength);

		return PaginateExpressionUtils.BuildStringMatch(valueExpression, value, startsWith, PaginateExpressionUtils.BuildLikePattern(value, startsWith, context), context);

	}

	protected void RequireLength(string value, int minimum, int maximum) {
		if (value.Length > maximum) throw new PaginateQueryException($"Filter '{Name}' pattern must not exceed {maximum} characters.") { Code = PaginateQueryError.FilterPatternTooLong };
		if (value.Length < minimum) throw new PaginateQueryException($"Filter '{Name}' pattern must be at least {minimum} characters.") { Code = PaginateQueryError.FilterPatternTooShort };
	}

	/// <summary>
	///     Converts a raw string value to a constant of the target type, optionally wrapped in
	///     <see cref="EF.Parameter{T}" /> for plan reuse.
	/// </summary>
	protected Expression ConvertValue(string value, Type targetType, PaginateExpressionContext context) { return ToConstant(ConvertRawValue(value, targetType, context), targetType, context); }

	/// <summary>
	///     Parses one criterion value, refusing a blank one first. A blank used to convert to <c>null</c> wherever
	///     the target was nullable, which is <c>$null</c> spelled implicitly — and the implicit spelling asked the
	///     field's operator allowlist nothing, so a configuration withholding <c>Null</c> answered the null rows
	///     anyway. It also read whichever type reached it, so a nested value-typed member the in-memory rewriter
	///     had lifted to <see cref="Nullable{T}" /> matched rows in memory while every relational provider answered
	///     400. There is one spelling for "no value" now, and it is the declared one. <c>string</c> is untouched:
	///     an empty string is a value, not an absence.
	/// </summary>
	private object? ConvertRawValue(string value, Type targetType, PaginateExpressionContext context) {
		if (targetType != typeof(string) && string.IsNullOrWhiteSpace(value)) {
			throw new PaginateQueryException($"Filter '{Name}' requires a value; use '$null' to match rows with no value.") { Code = PaginateQueryError.ValueEmpty };
		}

		return PaginateValueConverter.Convert(value, targetType, Name, context.UseDatabaseFunctions && !context.NonRelational);
	}

	/// <summary>Wraps an already-converted value as a constant of <paramref name="targetType" />, parameterized as above.</summary>
	private static Expression ToConstant(object? value, Type targetType, PaginateExpressionContext context) {
		var constant = Expression.Constant(value, targetType);
		return context.UseDatabaseFunctions ? PaginateExpressionUtils.ToDatabaseParameter(constant) : constant;
	}

	/// <summary>
	///     Splits a list criterion on commas. Entries are <b>not</b> trimmed: padding is part of the value, and
	///     trimming here made <c>$in:x</c> and <c>$eq:x</c> mean two different things on a string field.
	/// </summary>
	private string[] SplitValueList(string value, int maxFilterValues) {
		string[] values = value.Split(',', StringSplitOptions.RemoveEmptyEntries);

		return values.Length > maxFilterValues ? throw new PaginateQueryException($"Filter '{Name}' accepts at most {maxFilterValues} values.") { Code = PaginateQueryError.TooManyFilterValues } : values;
	}

	// EF Core's SQLite provider writes some values of these types into JSON in another form than into a column: a TimeOnly
	// of 10:30:00 becomes 10:30:00.0000000, and a float of 0.1 is 0.10000000149011612 in a column. A list parameter is
	// JSON, as a stored collection and an owned document are, while a parameter of one value is written like a column.
	// The engine cannot tell where a value comes from, so it is compared with both forms. The one value that then finds
	// another is a ulong above long.MaxValue held in JSON, which SQLite reads as a floating-point number.
	private static bool IsWrittenTwoWays(Type type, PaginateExpressionContext context) {
		if (!context.UseDatabaseFunctions || !context.MayBeSqlite) return false;

		var core = type.GetNullableUnderlyingType() ?? type;
		return core == typeof(TimeOnly) || core == typeof(TimeSpan) || core == typeof(float) || core == typeof(double) || core == typeof(ulong);
	}

	private static Type? GetEnumerableElementType(Type type) {

		if (type == typeof(string)) return null;

		if (type.IsArray) return type.GetElementType();

		if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)) return type.GetGenericArguments()[0];

		return type
			.GetInterfaces()
			.Where(item => item.IsGenericType && item.GetGenericTypeDefinition() == typeof(IEnumerable<>))
			.Select(item => item.GetGenericArguments()[0])
			.FirstOrDefault();

	}

}

[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
internal sealed class PaginateScalarFilterField<TEntity, TValue>(
	string name,
	Expression<Func<TEntity, TValue>> selector,
	Type type,
	IReadOnlySet<PaginateFilterOperator> operators
) : PaginateFilterField(name, type, operators) {

	public override Expression BuildExpression(ParameterExpression entity, PaginateFilterCriterion criterion, PaginateExpressionContext context, int maxFilterValues) {
		var valueExpression = ParameterReplaceVisitor.Replace(selector.Body, selector.Parameters[0], entity);
		if (context.InMemory) valueExpression = PaginateNullSafeRewriter.Rewrite(valueExpression, entity);

		return BuildOperatorExpression(valueExpression, criterion, context, maxFilterValues);
	}

}

[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
internal sealed class PaginateCollectionFilterField<TEntity, TElement>(
	string name,
	Expression<Func<TEntity, IEnumerable<TElement>>> collectionSelector,
	LambdaExpression valueSelector,
	Type type,
	IReadOnlySet<PaginateFilterOperator> operators
) : PaginateFilterField(name, type, operators) {

	private readonly static MethodInfo EnumerableAnyMethod = PaginateExpressionUtils
		.GetMethodByParameterCount(typeof(Enumerable).GetMethods(), nameof(Enumerable.Any), 2)
		.MakeGenericMethod(typeof(TElement));

	public override Expression BuildExpression(ParameterExpression entity, PaginateFilterCriterion criterion, PaginateExpressionContext context, int maxFilterValues) {

		var collectionExpression = ParameterReplaceVisitor.Replace(collectionSelector.Body, collectionSelector.Parameters[0], entity);
		var element = Expression.Parameter(typeof(TElement), "item");
		var valueExpression = ParameterReplaceVisitor.Replace(valueSelector.Body, valueSelector.Parameters[0], element);

		if (context.InMemory) {
			collectionExpression = PaginateNullSafeRewriter.Rewrite(collectionExpression, entity);
			valueExpression = PaginateNullSafeRewriter.Rewrite(valueExpression, element);
		}

		var predicateBody = BuildOperatorExpression(valueExpression, criterion, context, maxFilterValues);
		var predicate = Expression.Lambda<Func<TElement, bool>>(predicateBody, element);

		Expression any = Expression.Call(EnumerableAnyMethod, collectionExpression, predicate);

		// Any(null, …) throws rather than answering false, so an unloaded or genuinely empty navigation would take
		// down the in-memory leg for a request the database answers with no rows. EF never hands us a null here.
		return context.InMemory
			? Expression.AndAlso(Expression.NotEqual(collectionExpression, Expression.Constant(null, collectionExpression.Type)), any)
			: any;

	}

}

/// <summary>A filter the configuration writes as a condition of its own over the row and the parsed value.</summary>
[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
internal sealed class PaginatePredicateFilterField<TEntity, TValue>(
	string name,
	Expression<Func<TEntity, TValue, bool>> predicate
) : PaginateFilterField(name, typeof(TValue), EqualityOnly) {

	private readonly PaginatePredicate _predicate = new(name, predicate);

	public override int? GetMinValueLength(int minSearchLength) {
		if (Type != typeof(string)) return null;

		return _predicate.UsesMatches ? minSearchLength : 1;
	}

	internal override void UseWholeDays(TimeZoneInfo zone) {
		throw new InvalidOperationException($"WholeDays has nothing to change in '{Name}': FilterableWhere hands the parsed value to its own condition. Declare the field with Filterable instead.");
	}

	public override Expression BuildExpression(ParameterExpression entity, PaginateFilterCriterion criterion, PaginateExpressionContext context, int maxFilterValues) {

		RequireGranted(criterion.Operator);

		// The condition decides what becomes of a text, a pattern among other things, so it is measured like one.
		if (GetMinValueLength(context.MinSearchLength) is { } minimum) RequireLength(criterion.Value, minimum, context.MaxSearchLength);

		var pattern = PaginateExpressionUtils.BuildLikePattern(criterion.Value, false, context);
		var condition = _predicate.Bind(entity, ConvertValue(criterion.Value, typeof(TValue), context), criterion.Value, pattern, context);

		return criterion.Not ? Expression.Not(condition) : condition;

	}

}

internal sealed class ParameterReplaceVisitor(ParameterExpression source, Expression target) : ExpressionVisitor {

	public static Expression Replace(Expression expression, ParameterExpression source, Expression target) { return new ParameterReplaceVisitor(source, target).Visit(expression); }

	protected override Expression VisitParameter(ParameterExpression node) { return ReferenceEquals(node, source) ? target : base.VisitParameter(node); }

}
