namespace Janzen.Pagination.EntityFrameworkCore.Model;

/// <summary>Sort direction. In the query string: <c>field:ASC</c> or <c>field:DESC</c>.</summary>
public enum PaginateSortDirection {

	/// <summary>Ascending.</summary>
	Asc,

	/// <summary>Descending.</summary>
	Desc

}

/// <summary>
///     Where a sort puts the rows whose value is null. It counts from the start of the sorted list, whichever direction the
///     request sorts in.
/// </summary>
public enum PaginateNullOrder {

	/// <summary>
	///     Where the database puts them: PostgreSQL last in an ascending sort and first in a descending one, SQL Server,
	///     SQLite, and a plain <see cref="System.Linq.IQueryable" /> the other way round.
	/// </summary>
	ProviderDefault = 0,

	/// <summary>Before every row that has a value.</summary>
	First = 1,

	/// <summary>After every row that has a value.</summary>
	Last = 2

}

/// <summary>How a <c>search</c> term is read.</summary>
public enum PaginateSearchMode {

	/// <summary>The term is one piece of text, spaces included, and one searchable field has to contain it. The default.</summary>
	Phrase = 0,

	/// <summary>The term is split into words, and each of them has to be found in at least one of the searched fields, not necessarily the same one.</summary>
	AllWords = 1

}

/// <summary>
///     Filter operators. In the query string a filter is <c>filter.&lt;field&gt;={$not:}$op:value</c>, e.g.,
///     <c>filter.status=$eq:active</c> or <c>filter.age=$btw:18,65</c>.
/// </summary>
public enum PaginateFilterOperator {

	/// <summary>Equals (<c>$eq</c>).</summary>
	Eq,

	/// <summary>Value is in a comma-separated list (<c>$in</c>), e.g., <c>$in:1,2,3</c>.</summary>
	In,

	/// <summary>Is null (<c>$null</c>).</summary>
	Null,

	/// <summary>Case-insensitive pattern match (<c>$ilike</c>); native ILIKE with the PostgreSql package, otherwise portable LIKE.</summary>
	ILike,

	/// <summary>Starts with (<c>$sw</c>).</summary>
	StartsWith,

	/// <summary>Contains a substring (string fields) or contains a value (collection fields) (<c>$contains</c>).</summary>
	Contains,

	/// <summary>Less than (<c>$lt</c>).</summary>
	LessThan,

	/// <summary>Less than or equal (<c>$lte</c>).</summary>
	LessThanOrEqual,

	/// <summary>Greater than (<c>$gt</c>).</summary>
	GreaterThan,

	/// <summary>Greater than or equal (<c>$gte</c>).</summary>
	GreaterThanOrEqual,

	/// <summary>Between two comma-separated bounds, inclusive (<c>$btw</c>), e.g., <c>$btw:10,20</c>.</summary>
	Between

}

/// <summary>
///     How the values of <c>$contains</c> on a collection field are counted against <c>MaxFilterValues</c>. Each of
///     them is a condition of its own in the query, so their sum is what the database pays for.
/// </summary>
public enum PaginateContainsLimit {

	/// <summary>Added up over every criterion and every collection field of one request. The default.</summary>
	PerRequest,

	/// <summary>Counted in each criterion alone, the way <c>$in</c> is.</summary>
	PerCriterion,

	/// <summary>Not counted at all, so only the size of the request bounds the number of conditions.</summary>
	None

}
