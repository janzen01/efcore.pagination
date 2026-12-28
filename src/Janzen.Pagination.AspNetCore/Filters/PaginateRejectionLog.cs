using Janzen.Pagination.EntityFrameworkCore.Engine;
using Janzen.Pagination.EntityFrameworkCore.Model;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using System.Runtime.ExceptionServices;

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
	///     a debug entry for every other rejection. An application without logging services gets no entry. Control
	///     characters the caller sent are left out, so a request cannot start a line of its own in a plain-text log.
	/// </summary>
	public static void Write(HttpContext httpContext, PaginateQueryException exception) {
		// Annotated as never null, and null all the same on a context built outside a host.
		if (httpContext.RequestServices?.GetService<ILoggerFactory>()?.CreateLogger(Category) is not { } logger) return;

		if (exception.Code == PaginateQueryError.ValueTypeNotSupported) ValueTypeNotSupported(logger, PaginateInputGuard.StripControlCharacters(exception.Message));
		// Asked first, because the copy reads a cause that belongs to a consumer's parser.
		else if (logger.IsEnabled(LogLevel.Debug)) QueryRejected(logger, exception.Code, WithoutControlCharacters(exception));
	}

	/// <summary>
	///     The exception itself, unless the caller's text put a control character into it: then a copy with the same
	///     code, causes, and stack traces. A rejection no value conversion raised does not say whose its control
	///     characters are, so they count as the caller's.
	/// </summary>
	private static PaginateQueryException WithoutControlCharacters(PaginateQueryException exception) {

		if (!(exception.ValueHadControlCharacters ?? HasControlCharacters(exception))) return exception;

		var copy = new PaginateQueryException(PaginateInputGuard.StripControlCharacters(exception.Message), CopyCause(exception.InnerException)!) { Code = exception.Code };
		CopyStackTrace(exception, copy);

		return copy;

	}

	private static bool HasControlCharacters(Exception? exception) {
		return exception is not null && (exception.Message.Any(char.IsControl) || HasControlCharacters(exception.InnerException));
	}

	/// <summary>A cause can be of any type, which nothing here can construct, so the copy names the type in its message.</summary>
	private static Exception? CopyCause(Exception? cause) {

		if (cause is null) return null;

		var copy = new Exception(PaginateInputGuard.StripControlCharacters($"{cause.GetType()}: {cause.Message}"), CopyCause(cause.InnerException));
		CopyStackTrace(cause, copy);

		return copy;

	}

	// A cause that was returned rather than thrown, as NodaTime does it, has no stack trace.
	private static void CopyStackTrace(Exception from, Exception to) {
		if (from.StackTrace is { } stackTrace) ExceptionDispatchInfo.SetRemoteStackTrace(to, stackTrace);
	}

	[LoggerMessage(EventId = 1, EventName = "QueryRejected", Level = LogLevel.Debug, Message = "Pagination query rejected with 400: {Code}.")]
	private static partial void QueryRejected(ILogger logger, PaginateQueryError code, Exception exception);

	[LoggerMessage(EventId = 2, EventName = "ValueTypeNotSupported", Level = LogLevel.Warning, Message = "{Reason} The field is declared filterable, but no registered or built-in parser accepts the type this operator needs.")]
	private static partial void ValueTypeNotSupported(ILogger logger, string reason);

}
