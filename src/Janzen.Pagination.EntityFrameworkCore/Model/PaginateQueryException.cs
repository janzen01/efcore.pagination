namespace Janzen.Pagination.EntityFrameworkCore.Model;

/// <summary>
///     Thrown when a pagination request is invalid (unknown field, malformed filter or sort, out-of-range
///     page or limit). The ASP.NET Core integration translates it to a 400 ProblemDetails response, so the
///     message must stay client-safe.
/// </summary>
public sealed class PaginateQueryException : Exception {

	/// <summary>
	///     Machine-readable cause, set by the engine where it rejects and emitted as the <c>code</c> member of the
	///     400. Branch on this rather than on <see cref="Exception.Message" />, whose wording is prose that cannot
	///     be localized and that a client matching it would pin permanently. An exception constructed outside the
	///     engine carries <see cref="PaginateQueryError.Unspecified" />.
	/// </summary>
	public PaginateQueryError Code { get; init; }

	/// <summary>
	///     Set when the rejected value held a control character. The cause belongs to a parser, which may quote the
	///     value as it was sent, and a cause can hold line breaks of its own, so its text alone does not tell.
	/// </summary>
	internal bool ValueHadControlCharacters { get; set; }

	/// <summary>Creates the exception with a client-safe message.</summary>
	public PaginateQueryException(string message) : base(message) { }

	/// <summary>Creates the exception with a client-safe message and the underlying cause (never surfaced to clients).</summary>
	public PaginateQueryException(string message, Exception innerException) : base(message, innerException) { }

}
