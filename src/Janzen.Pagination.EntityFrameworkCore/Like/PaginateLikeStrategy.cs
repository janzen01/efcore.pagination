using Janzen.Pagination.EntityFrameworkCore.Engine;
using Janzen.Pagination.EntityFrameworkCore.Model;

using System.Linq.Expressions;

namespace Janzen.Pagination.EntityFrameworkCore.Like;

/// <summary>Makes an <see cref="IPaginateLikeStrategy" /> of a single expression: <see cref="Create" />.</summary>
public static class PaginateLikeStrategy {

	/// <summary>
	///     A strategy whose whole pattern match is <paramref name="match" />, an expression over the column and the
	///     pattern that EF Core can translate. <paramref name="preferredExampleOperator" /> and
	///     <paramref name="wildcardLookalikes" /> are what the strategy answers for
	///     <see cref="IPaginateLikeStrategy.PreferredExampleOperator" /> and
	///     <see cref="IPaginateLikeStrategy.WildcardLookalikes" />.
	/// </summary>
	/// <remarks>
	///     The pattern is already escaped, so the match has to pass <see cref="PaginateLikeDefaults.EscapeCharacter" />
	///     as the escape character: <c>(value, pattern) =&gt; EF.Functions.Like(value, pattern, PaginateLikeDefaults.EscapeCharacter)</c>.
	///     <see cref="IPaginateLikeStrategy.BuildLike" /> says what goes missing without it.
	/// </remarks>
	public static IPaginateLikeStrategy Create(Expression<Func<string, string, bool>> match, PaginateFilterOperator? preferredExampleOperator = null, string wildcardLookalikes = "") {

		ArgumentNullException.ThrowIfNull(match);
		ArgumentNullException.ThrowIfNull(wildcardLookalikes);

		return new ExpressionLikeStrategy(match, preferredExampleOperator, wildcardLookalikes);

	}

	private sealed class ExpressionLikeStrategy(Expression<Func<string, string, bool>> match, PaginateFilterOperator? preferredExampleOperator, string wildcardLookalikes) : IPaginateLikeStrategy {

		private readonly Expression _match = new EscapeCharacterInliner().Visit(match.Body);

		public PaginateFilterOperator? PreferredExampleOperator => preferredExampleOperator;

		public string WildcardLookalikes => wildcardLookalikes;

		public Expression BuildLike(Expression value, Expression pattern) {
			var withValue = ParameterReplaceVisitor.Replace(_match, match.Parameters[0], value);
			return ParameterReplaceVisitor.Replace(withValue, match.Parameters[1], pattern);
		}

	}

	// EF Core sends a static property as one more SQL parameter; the shipped strategies write the character itself.
	private sealed class EscapeCharacterInliner : ExpressionVisitor {
		protected override Expression VisitMember(MemberExpression node) {
			return node.Member.DeclaringType == typeof(PaginateLikeDefaults) && node.Member.Name == nameof(PaginateLikeDefaults.EscapeCharacter)
				? Expression.Constant(PaginateLikeDefaults.EscapeCharacter)
				: base.VisitMember(node);
		}
	}

}
