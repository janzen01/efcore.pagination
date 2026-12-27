using Janzen.Pagination.EntityFrameworkCore.Configuration;
using Janzen.Pagination.EntityFrameworkCore.Model;

using Microsoft.EntityFrameworkCore;

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace Janzen.Pagination.EntityFrameworkCore.Engine;

/// <summary>Internal marker for field types carrying optional per-field metadata: a <see cref="PaginateBadge" /> and a <c>When</c> condition (<c>null</c> = unconditional; the field is enabled unless the condition is <c>false</c>).</summary>
internal interface IPaginateFieldTarget {
	PaginateBadge? Badge { get; set; }
	bool? Condition { get; set; }
}

internal sealed record PaginateSortField(string Name, LambdaExpression Selector, Type Type) : IPaginateFieldTarget {
	// These settable auto-props join the record's synthesized equality, but these field records are only ever
	// stored as FrozenDictionary values and never compared — harmless. Not worth converting to a class.
	public PaginateBadge? Badge { get; set; }
	public bool? Condition { get; set; }
}

internal sealed record PaginateSearchField<TEntity>(string Name, Expression<Func<TEntity, string?>> Selector) : IPaginateFieldTarget {
	public PaginateBadge? Badge { get; set; }
	public bool? Condition { get; set; }
}

[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
internal abstract class PaginateFilterField(
	string name,
	Type type,
	IReadOnlySet<PaginateFilterOperator> operators
) : IPaginateFieldTarget {

	public PaginateBadge? Badge { get; set; }
	public bool? Condition { get; set; }

	private readonly static MethodInfo EnumerableContainsMethod =
		PaginateExpressionUtils.GetMethodByParameterCount(typeof(Enumerable).GetMethods(), nameof(Enumerable.Contains), 2);

	private readonly static MethodInfo ObjectEqualsMethod = typeof(object).GetMethod(nameof(Equals), [typeof(object)])!;

	private readonly static MethodInfo EnumerableAllMethod =
		PaginateExpressionUtils.GetMethodByParameterCount(typeof(Enumerable).GetMethods(), nameof(Enumerable.All), 2);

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
	private Type? ElementType { get; } = GetEnumerableElementType(type);

	public IReadOnlySet<PaginateFilterOperator> Operators { get; } = operators;

	public abstract Expression BuildExpression(ParameterExpression entity, PaginateFilterCriterion criterion, PaginateExpressionContext context, int maxFilterValues);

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

	protected Expression BuildOperatorExpression(Expression valueExpression, PaginateFilterCriterion criterion, PaginateExpressionContext context, int maxFilterValues) {

		if (!Operators.Contains(criterion.Operator)) {
			throw new PaginateQueryException($"Filter '{Name}' does not support operator '{PaginateFilterParser.GetOperatorToken(criterion.Operator)}'.") { Code = PaginateQueryError.FilterOperatorNotAllowed };
		}

		var expression = criterion.Operator switch {
			PaginateFilterOperator.Eq => BuildEqualityExpression(valueExpression, criterion.Value, context),
			PaginateFilterOperator.In => BuildInExpression(valueExpression, criterion.Value, context, maxFilterValues),
			PaginateFilterOperator.Null => BuildNullExpression(valueExpression),
			PaginateFilterOperator.ILike => BuildStringPatternExpression(valueExpression, criterion.Value, false, context),
			PaginateFilterOperator.StartsWith => BuildStringPatternExpression(valueExpression, criterion.Value, true, context),
			PaginateFilterOperator.Contains => BuildContainsExpression(valueExpression, criterion.Value, context, maxFilterValues),
			PaginateFilterOperator.LessThan => BuildComparison(valueExpression, criterion.Value, Expression.LessThan, context),
			PaginateFilterOperator.LessThanOrEqual => BuildComparison(valueExpression, criterion.Value, Expression.LessThanOrEqual, context),
			PaginateFilterOperator.GreaterThan => BuildComparison(valueExpression, criterion.Value, Expression.GreaterThan, context),
			PaginateFilterOperator.GreaterThanOrEqual => BuildComparison(valueExpression, criterion.Value, Expression.GreaterThanOrEqual, context),
			PaginateFilterOperator.Between => BuildBetweenExpression(valueExpression, criterion.Value, context, maxFilterValues),
			_ => throw new PaginateQueryException($"Filter operator '{criterion.Operator}' is not supported.") { Code = PaginateQueryError.FilterOperatorUnsupported }
		};

		return criterion.Not ? Expression.Not(expression) : expression;

	}

	/// <summary>
	///     Builds the <c>$eq</c> predicate. A value can parse cleanly and still have no operator for the factory to
	///     use: a plain <c>struct</c> registered through <c>PaginateTypeSupport</c> declares no <c>op_Equality</c>,
	///     and <see cref="Expression.Equal(Expression, Expression)" /> answers that with an
	///     <see cref="InvalidOperationException" />. Such a type is compared through <see cref="object.Equals(object)" />
	///     instead, which every type has and which EF Core translates to the same <c>col = @p</c>.
	/// </summary>
	private Expression BuildEqualityExpression(Expression valueExpression, string value, PaginateExpressionContext context) {

		var constant = ConvertValue(value, valueExpression.Type, context);

		try {
			return Expression.Equal(valueExpression, constant);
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

	private MethodCallExpression BuildInExpression(Expression valueExpression, string value, PaginateExpressionContext context, int maxFilterValues) {

		string[] values = SplitValueList(value, maxFilterValues);
		if (values.Length == 0) throw new PaginateQueryException($"Filter '{Name}' requires at least one '$in' value.") { Code = PaginateQueryError.FilterValueCountInvalid };

		var valueType = valueExpression.Type;
		var containsMethod = EnumerableContainsMethod.MakeGenericMethod(valueType);

		// A bare parameter is the element of a stored collection itself (FilterableMany over p.Times, t => t), or its
		// Value where the elements are nullable, and SQLite reads both out of JSON. Everything else is taken for a
		// column.
		var source = valueExpression is MemberExpression { Expression: { } owner } && owner.Type.GetNullableUnderlyingType() is not null ? owner : valueExpression;
		bool perValue = source is not ParameterExpression && IsTime(valueType.GetNullableUnderlyingType() ?? valueType);

		return Expression.Call(containsMethod, BuildValueList(values, valueType, perValue, context), valueExpression);

	}

	/// <summary>
	///     Converts the values of a list criterion into the one collection the predicate is built over: a constant
	///     array, sent to a database as a single parameter, so the statement does not depend on how many values the
	///     caller listed.
	/// <para>
	///     <paramref name="perValue" /> asks for one parameter per value instead, for a column whose values EF Core's
	///     SQLite provider writes differently into the JSON of a collection parameter. A scalar parameter is written
	///     the way the column is. A whole-second <see cref="TimeOnly" /> or <see cref="TimeSpan" /> is
	///     <c>10:30:00</c> in the column and <c>10:30:00.0000000</c> in the JSON; a <see cref="float" /> gains digits
	///     when the column widens it; a <see cref="double" /> between 2^53 and 1e17 can be written as a different
	///     integer; and a <see cref="ulong" /> above <see cref="long.MaxValue" /> is read back as a floating-point
	///     number. <c>$contains</c> asks for all of these. <c>$in</c> asks for the two time types, and still compares
	///     the other three through JSON.
	/// </para>
	/// <para>
	///     The callers decide from the selector, not the model, so some shapes are beyond them: a type converted to one
	///     of these has the same problem, a member of an owned or complex type mapped to JSON is not a column, and
	///     neither is a value computed from a stored collection.
	/// </para>
	/// </summary>
	private Expression BuildValueList(string[] values, Type elementType, bool perValue, PaginateExpressionContext context) {

		if (context.UseDatabaseFunctions && perValue) return Expression.NewArrayInit(elementType, values.Select(value => ConvertValue(value, elementType, context)));

		var converted = Array.CreateInstance(elementType, values.Length);

		for (int i = 0; i < values.Length; i++) converted.SetValue(ConvertRawValue(values[i], elementType, context), i);

		return ToConstant(converted, converted.GetType(), context);

	}

	private BinaryExpression BuildBetweenExpression(Expression valueExpression, string value, PaginateExpressionContext context, int maxFilterValues) {

		string[] values = SplitValueList(value, maxFilterValues);
		if (values.Length != 2) throw new PaginateQueryException($"Filter '{Name}' requires exactly two '$btw' values.") { Code = PaginateQueryError.FilterValueCountInvalid };

		return Expression.AndAlso(
			BuildComparison(valueExpression, values[0], Expression.GreaterThanOrEqual, context),
			BuildComparison(valueExpression, values[1], Expression.LessThanOrEqual, context)
		);

	}

	/// <summary>
	///     Builds one range comparison. The expression factories define no relational operator for enums, strings or
	///     <see cref="Guid" />, so each gets a translatable stand-in rather than the build-time exception that used to
	///     escape as a 500 for a request the field's own operator allowlist had permitted.
	/// </summary>
	private Expression BuildComparison(Expression valueExpression, string value, Func<Expression, Expression, BinaryExpression> comparison, PaginateExpressionContext context) {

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
			// enum to text — in which case this filter does not translate, which is exactly how it behaved before.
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

		// A projection over a navigation (p.Children.Select(c => c.Time)) reads a column of the joined table. SQLite
		// keeps a stored collection as JSON, so there the single parameter is the form that compares equal.
		bool projected = valueExpression is MethodCallExpression call && (call.Method.DeclaringType == typeof(Enumerable) || call.Method.DeclaringType == typeof(Queryable));
		var core = elementType.GetNullableUnderlyingType() ?? elementType;
		bool perValue = projected && (IsTime(core) || core == typeof(float) || core == typeof(double) || core == typeof(ulong));
		var item = Expression.Parameter(elementType, "value");

		// Every listed value has to be in the collection. One All(...) rather than a chain of AND-ed predicates,
		// because a chain nests one level deeper per value and a long list runs into the depth a provider accepts.
		Expression all = Expression.Call(
			EnumerableAllMethod.MakeGenericMethod(elementType),
			BuildValueList(values, elementType, perValue, context),
			Expression.Lambda(Expression.Call(EnumerableContainsMethod.MakeGenericMethod(elementType), collectionExpression, item), item)
		);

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

		if (value.Length > context.MaxSearchLength) {
			throw new PaginateQueryException($"Filter '{Name}' pattern must not exceed {context.MaxSearchLength} characters.") { Code = PaginateQueryError.FilterPatternTooLong };
		}

		if (value.Length < context.MinSearchLength) {
			throw new PaginateQueryException($"Filter '{Name}' pattern must be at least {context.MinSearchLength} characters.") { Code = PaginateQueryError.FilterPatternTooShort };
		}

		var notNull = Expression.NotEqual(valueExpression, Expression.Constant(null, valueExpression.Type));

		Expression patternExpression;

		// Two-way rather than three: there is no third construct to fall back to. A provider that is neither EF
		// Core nor EnumerableQuery cannot run EF.Functions.Like, so it takes the in-memory shape and the
		// documented contract — EF Core, or a plain IQueryable — is what says that is the supported set.
		if (context.UseDatabaseFunctions) {
			string escaped = PaginateExpressionUtils.EscapeLikePattern(value);
			var pattern = PaginateExpressionUtils.ToDatabaseParameter(Expression.Constant(startsWith ? $"{escaped}%" : $"%{escaped}%"));
			patternExpression = context.LikeStrategy.BuildLike(valueExpression, pattern);
		} else {
			patternExpression = PaginateExpressionUtils.BuildInMemoryStringMatchExpression(valueExpression, value, startsWith);
		}

		return Expression.AndAlso(notNull, patternExpression);

	}

	/// <summary>
	///     Converts a raw string value to a constant of the target type, optionally wrapped in
	///     <see cref="EF.Parameter{T}" /> for plan reuse.
	/// </summary>
	private Expression ConvertValue(string value, Type targetType, PaginateExpressionContext context) { return ToConstant(ConvertRawValue(value, targetType, context), targetType, context); }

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

	private static bool IsTime(Type type) { return type == typeof(TimeOnly) || type == typeof(TimeSpan); }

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

internal sealed class ParameterReplaceVisitor(ParameterExpression source, Expression target) : ExpressionVisitor {

	public static Expression Replace(Expression expression, ParameterExpression source, Expression target) { return new ParameterReplaceVisitor(source, target).Visit(expression); }

	protected override Expression VisitParameter(ParameterExpression node) { return ReferenceEquals(node, source) ? target : base.VisitParameter(node); }

}
