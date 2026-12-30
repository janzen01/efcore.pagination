using Janzen.Pagination.EntityFrameworkCore.Model;

using System.Linq.Expressions;

namespace Janzen.Pagination.EntityFrameworkCore.Like;

/// <summary>Builds a database-translatable case-insensitive pattern match.</summary>
public interface IPaginateLikeStrategy {

	/// <summary>
	///     The operator that best represents this strategy in generated documentation.
	///     Return <see langword="null" /> for no preference: the example is then <c>$eq</c> where the field allows it,
	///     and otherwise the first operator it allows in the order of <see cref="PaginateFilterOperator" />, with
	///     <c>$null</c> last.
	/// </summary>
	PaginateFilterOperator? PreferredExampleOperator { get; }

	/// <summary>
	///     Builds the pattern-match expression. <paramref name="value" /> is the column expression;
	///     <paramref name="pattern" /> is the (already escaped and EF-parameterized) LIKE pattern.
	/// </summary>
	/// <remarks>
	///     The escaping keys off <see cref="PaginateLikeDefaults.EscapeCharacter" />, so the call this returns
	///     <b>must</b> declare that character as its explicit <c>ESCAPE</c> argument. Omit it and the engine's
	///     escaping of <c>\</c>, <c>%</c>, <c>_</c>, <c>[</c>, and <see cref="WildcardLookalikes" /> — on SQL Server
	///     also of the characters a code page can turn into one of them — stays in the pattern as literal text the
	///     data would have to contain, so every value carrying one of those characters silently stops matching. The
	///     match set only ever narrows, and it narrows wherever the provider has no default escape character —
	///     SQLite and SQL Server among them; PostgreSQL and MySQL treat <c>\</c> as the default and keep working
	///     by accident. <see cref="PaginateLikeStrategy.Create" /> makes a strategy of one expression, and
	///     <see cref="PaginateLikeStrategyBase" /> passes the escape character for you.
	/// </remarks>
	Expression BuildLike(Expression value, Expression pattern);

	/// <summary>
	///     The characters the call from <see cref="BuildLike" /> turns into <c>%</c>, <c>_</c>, or the escape character,
	///     each written once and without a separator. The engine escapes them like the wildcards themselves. Empty
	///     unless a strategy passes the pattern through a function that replaces characters, such as PostgreSQL's
	///     <c>unaccent</c>, which makes a <c>%</c> of the fullwidth <c>U+FF05</c>.
	/// </summary>
	/// <remarks>A default interface member so an existing external implementation of this interface keeps compiling.</remarks>
	string WildcardLookalikes => "";

}
