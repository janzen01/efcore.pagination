using Janzen.Pagination.EntityFrameworkCore.Model;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Janzen.Pagination.AspNetCore.Filters;

/// <summary>
///     The log entry behind a 400, shared by <see cref="PaginateExceptionFilter" /> and
///     <see cref="PaginateExceptionEndpointFilter" />. The response never carries the inner exception, so without
///     this entry the cause of a rejection is lost.
/// </summary>
internal static partial class PaginateRejectionLog {

	private const string Category = "Janzen.Pagination.AspNetCore";

	/// <summary>
	///     Writes the entry for <paramref name="exception" />: a warning when the server cannot parse the type of a
	///     field it declares filterable, because no value a caller sends with the operator that refused it can work, and
	///     a debug entry for every other rejection. An application without logging services gets no entry.
	/// </summary>
	public static void Write(HttpContext httpContext, PaginateQueryException exception) {
		// Annotated as never null, and null all the same on a context built outside a host.
		if (httpContext.RequestServices?.GetService<ILoggerFactory>()?.CreateLogger(Category) is not { } logger) return;

		if (exception.Code == PaginateQueryError.ValueTypeNotSupported) ValueTypeNotSupported(logger, exception.Message);
		else QueryRejected(logger, exception.Code, exception);
	}

	[LoggerMessage(EventId = 1, EventName = "QueryRejected", Level = LogLevel.Debug, Message = "Pagination query rejected with 400: {Code}.")]
	private static partial void QueryRejected(ILogger logger, PaginateQueryError code, Exception exception);

	[LoggerMessage(EventId = 2, EventName = "ValueTypeNotSupported", Level = LogLevel.Warning, Message = "{Reason} The field is declared filterable, but nothing can parse its type.")]
	private static partial void ValueTypeNotSupported(ILogger logger, string reason);

}
