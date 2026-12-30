using Janzen.Pagination.EntityFrameworkCore.Configuration;

using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;

namespace Janzen.Pagination.EntityFrameworkCore.Engine;

/// <summary>A condition the configuration writes itself, over the row and a value from the request.</summary>
internal sealed class PaginatePredicate {

	private readonly static MethodInfo MatchesMethod = typeof(PaginateFunctions).GetMethod(nameof(PaginateFunctions.Matches))!;

	private readonly string _field;
	private readonly LambdaExpression _predicate;

	public PaginatePredicate(string field, LambdaExpression predicate) {

		_field = field;
		_predicate = predicate;

		// Asked while the configuration is built, so a wrong call is an error there rather than on the first request.
		_ = new MatchesVisitor(predicate.Parameters[1], field, _ => {
			UsesMatches = true;
			return Expression.Constant(true);
		}).Visit(predicate.Body);

	}

	/// <summary>Whether the condition calls <see cref="PaginateFunctions.Matches" />, so the value is a search term and its minimum length applies.</summary>
	public bool UsesMatches { get; private set; }

	/// <summary>
	///     The condition over <paramref name="entity" /> with <paramref name="value" /> in the place of its parameter.
	///     <paramref name="term" /> and <paramref name="pattern" /> are that value as <see cref="PaginateFunctions.Matches" />
	///     needs it.
	/// </summary>
	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public Expression Bind(ParameterExpression entity, Expression value, string term, Expression? pattern, PaginateExpressionContext context) {

		var body = new MatchesVisitor(
			_predicate.Parameters[1],
			_field,
			text => PaginateExpressionUtils.BuildStringMatch(context.InMemory ? MakeNullSafe(text) : text, term, false, pattern, context)
		).Visit(_predicate.Body);

		body = ParameterReplaceVisitor.Replace(body, _predicate.Parameters[1], value);
		return ParameterReplaceVisitor.Replace(body, _predicate.Parameters[0], entity);

	}

	// The text may hang off the row or off an element of one of its collections, so the root is read from the chain.
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	private static Expression MakeNullSafe(Expression text) {
		var root = text;
		while (root is MemberExpression { Expression: { } parent }) root = parent;

		return root is ParameterExpression parameter ? PaginateNullSafeRewriter.Rewrite(text, parameter) : text;
	}

	private sealed class MatchesVisitor(ParameterExpression value, string field, Func<Expression, Expression> replace) : ExpressionVisitor {

		protected override Expression VisitMethodCall(MethodCallExpression node) {

			if (node.Method != MatchesMethod) return base.VisitMethodCall(node);

			return node.Arguments[1] == value
				? replace(node.Arguments[0])
				: throw new InvalidOperationException($"{nameof(PaginateFunctions)}.{nameof(PaginateFunctions.Matches)} in field '{field}' takes the condition's own value parameter '{value.Name}' as its second argument, unchanged.");

		}

	}

}
