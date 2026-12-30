using Janzen.Pagination.EntityFrameworkCore.Configuration;
using Janzen.Pagination.EntityFrameworkCore.Model;

using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace Janzen.Pagination.EntityFrameworkCore.Engine;

internal abstract class PaginateSearchField<TEntity>(string name, Type type) : IPaginateFieldTarget {

	public PaginateBadge? Badge { get; set; }
	public bool? Condition { get; set; }
	public string? Description { get; set; }

	public string Name { get; } = name;

	public Type Type { get; } = type;

	/// <summary>
	///     Whether a row matches <paramref name="term" /> in this field, or <see langword="null" /> when no row can.
	///     <paramref name="pattern" /> is what <see cref="PaginateExpressionUtils.BuildLikePattern" /> makes of the term.
	/// </summary>
	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public abstract Expression? BuildExpression(ParameterExpression entity, string term, Expression? pattern, PaginateExpressionContext context);

}

internal sealed class PaginateTextSearchField<TEntity>(string name, Expression<Func<TEntity, string?>> selector) : PaginateSearchField<TEntity>(name, typeof(string)) {

	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public override Expression BuildExpression(ParameterExpression entity, string term, Expression? pattern, PaginateExpressionContext context) {
		var text = ParameterReplaceVisitor.Replace(selector.Body, selector.Parameters[0], entity);
		if (context.InMemory) text = PaginateNullSafeRewriter.Rewrite(text, entity);

		return PaginateExpressionUtils.BuildStringMatch(text, term, false, pattern, context);
	}

}

/// <summary>A field found by a condition of the configuration's own.</summary>
internal sealed class PaginatePredicateSearchField<TEntity>(string name, Expression<Func<TEntity, string, bool>> predicate) : PaginateSearchField<TEntity>(name, typeof(string)) {

	private readonly PaginatePredicate _predicate = new(name, predicate);

	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public override Expression BuildExpression(ParameterExpression entity, string term, Expression? pattern, PaginateExpressionContext context) {
		var value = Expression.Constant(term);

		return _predicate.Bind(entity, context.UseDatabaseFunctions ? PaginateExpressionUtils.ToDatabaseParameter(value) : value, term, pattern, context);
	}

}

/// <summary>A field found by its whole value. The comparison is the <c>$eq</c> of a filter over the same selector.</summary>
[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
internal sealed class PaginateValueSearchField<TEntity, TValue> : PaginateSearchField<TEntity> {

	private readonly PaginateScalarFilterField<TEntity, TValue> _filter;

	public PaginateValueSearchField(string name, Expression<Func<TEntity, TValue>> selector) : base(name, typeof(TValue)) {

		_filter = new PaginateScalarFilterField<TEntity, TValue>(name, selector, typeof(TValue), PaginateFilterField.EqualityOnly);

		// Any text will do: the question is whether something reads the type at all.
		if (TryConvert("0", false, out var error) || error?.Code != PaginateQueryError.ValueTypeNotSupported) return;

		throw new InvalidOperationException($"SearchableValue needs a type a value can be read into; nothing reads '{typeof(TValue).Name}' of field '{name}'. A type an add-on or a parser of your own supports (UseNodaTime, RegisterValueParser) has to be registered before the configuration is built.");

	}

	public override Expression? BuildExpression(ParameterExpression entity, string term, Expression? pattern, PaginateExpressionContext context) {
		return TryConvert(term, context.UseDatabaseFunctions && !context.NonRelational, out _)
			? _filter.BuildExpression(entity, new PaginateFilterCriterion(PaginateFilterOperator.Eq, term, false, null), context, 1)
			: null;
	}

	// A term that is no value of this type is the ordinary case here, a name typed into the box that also takes a number.
	// The parsers report it by throwing, which costs microseconds beside a query.
	private bool TryConvert(string term, bool database, out PaginateQueryException? error) {
		try {
			error = null;
			return PaginateValueConverter.Convert(term, typeof(TValue), Name, database) is not null;
		} catch (PaginateQueryException exception) {
			error = exception;
			return false;
		}
	}

}
