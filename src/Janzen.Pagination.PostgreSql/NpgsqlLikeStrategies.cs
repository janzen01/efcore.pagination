using Janzen.Pagination.EntityFrameworkCore.Like;
using Janzen.Pagination.EntityFrameworkCore.Model;
using Janzen.Pagination.PostgreSql.Like;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

using System.Linq.Expressions;

namespace Janzen.Pagination.PostgreSql;

/// <summary>
///     The pattern-match strategies for PostgreSQL. Pass one to <c>UseLikeStrategy(...)</c> for the whole process, or to
///     <c>WithLikeStrategy(...)</c> for one configuration.
/// </summary>
public static class NpgsqlLikeStrategies {

	// What the rules PostgreSQL ships for unaccent turn into %, _, or \; PostgreSqlLegTests reads them off a server.
	private const string UnaccentLookalikes = "\u2216\uFE68\uFE6A\uFF05\uFF3C\uFF3F";

	/// <summary>Native <c>ILIKE</c>, which ignores case. The strategy <c>UsePostgreSql()</c> registers.</summary>
	public static IPaginateLikeStrategy ILike { get; } = new NpgsqlLikeStrategy();

	/// <summary>
	///     <c>unaccent(column) ILIKE unaccent(pattern)</c>, which ignores case and diacritics: <c>novak</c> finds
	///     <c>Novák</c>. The database needs the <c>unaccent</c> extension; without it every pattern match fails.
	/// </summary>
	/// <remarks>
	///     No index can serve it, because PostgreSQL does not accept <c>unaccent</c> in one. Use
	///     <see cref="UnaccentWith" /> on a table where that matters.
	/// </remarks>
	public static IPaginateLikeStrategy Unaccent { get; } = UnaccentWith(text => EF.Functions.Unaccent(text));

	/// <summary>
	///     <see cref="Unaccent" /> through <paramref name="function" />, a database function of your own mapped with
	///     <c>HasDbFunction</c>. An <c>IMMUTABLE</c> one can carry an index.
	/// </summary>
	/// <remarks>
	///     The function is expected to use the rules PostgreSQL ships for <c>unaccent</c>. If yours turn another character
	///     into <c>%</c>, <c>_</c>, or <c>\</c>, write the strategy with <see cref="PaginateLikeStrategy.Create" /> and name
	///     that character there.
	/// </remarks>
	public static IPaginateLikeStrategy UnaccentWith(Expression<Func<string, string?>> function) {

		ArgumentNullException.ThrowIfNull(function);

		var value = Expression.Parameter(typeof(string), "value");
		var pattern = Expression.Parameter(typeof(string), "pattern");
		var match = Expression.Lambda<Func<string, string, bool>>(new NpgsqlLikeStrategy().BuildLike(Apply(value), Apply(pattern)), value, pattern);

		return PaginateLikeStrategy.Create(match, PaginateFilterOperator.ILike, UnaccentLookalikes);

		Expression Apply(Expression text) { return ReplacingExpressionVisitor.Replace(function.Parameters[0], text, function.Body); }

	}

}
