namespace Janzen.Pagination.EntityFrameworkCore.Configuration;

/// <summary>
///     Functions for the conditions given to <see cref="PaginateConfigBuilder{TEntity}.FilterableWhere{TValue}" /> and
///     <see cref="PaginateConfigBuilder{TEntity}.SearchableWhere" />. The engine replaces the call before the query runs, so none
///     of them works anywhere else.
/// </summary>
public static class PaginateFunctions {

	/// <summary>
	///     Whether <paramref name="text" /> contains <paramref name="value" />, compared the way <c>search</c> compares: with the
	///     configuration's pattern-match strategy, with <c>%</c> and <c>_</c> taken literally, and with a null never matching.
	///     <paramref name="value" /> has to be the condition's own second parameter, unchanged.
	/// </summary>
	/// <remarks>
	///     <c>x.Name.Contains(value)</c> is a different comparison: it ignores <c>UsePostgreSql()</c>, is case-sensitive on most
	///     databases, and does not ask <c>WithMinSearchLength</c>.
	/// </remarks>
	public static bool Matches(string? text, string value) {
		throw new InvalidOperationException($"{nameof(PaginateFunctions)}.{nameof(Matches)} works only inside a condition given to FilterableWhere or SearchableWhere.");
	}

}
