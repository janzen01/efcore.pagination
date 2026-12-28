using Janzen.Pagination.AspNetCore.Filters;
using Janzen.Pagination.NodaTime;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

using NodaTime;

using System.Globalization;

namespace Janzen.Pagination.Tests.AspNetCore;

/// <summary>
///     What a rejected query leaves in the server's log. The exceptions are the engine's own, handed to each
///     filter; that the entries survive a real host is <see cref="MvcPipelineTests" />' half.
/// </summary>
public sealed class RejectionLogTests {

	public enum Pipeline { Mvc, MinimalApi }

	public sealed record Visit(int Id, LocalDate Day, List<string> Tags, Level Level);

	/// <summary>Declared here because a parser registration is process-wide and cannot be undone.</summary>
	public sealed record Level(int Value);

	private sealed class UnreadableException : FormatException {

		public override string Message => throw new NotSupportedException();

	}

	private static object ParseLevel(string value) {

		if (value.StartsWith("unreadable", StringComparison.Ordinal)) throw new UnreadableException();
		if (value == "top") throw new PaginateQueryException("Pick one of:\n- 1\n- 5", new FormatException());

		try {
			int level = int.Parse(value, CultureInfo.InvariantCulture);
			return level <= 5 ? new Level(level) : throw new ArgumentOutOfRangeException(nameof(value), level, "The highest level is 5.");
		} catch (FormatException exception) {
			throw new ArgumentException($"'{value}' is not a level.", exception);
		}

	}

	// Lazy, because the NodaTime registration has to land before the configuration is built.
	private readonly static Lazy<PaginateConfig<Visit>> Config = new(() => {

		PaginateNodaTime.Register();
		PaginateTypeSupport.RegisterValueParser(typeof(Level), ParseLevel);

		return PaginateConfig<Visit>.Create(b => b
			.WithLimits(50, 50)
			.WithTieBreaker(v => v.Id)
			.Filterable("id", v => v.Id, PaginateFilterOperator.Eq)
			.Filterable("day", v => v.Day, PaginateFilterOperator.Eq)
			.Filterable("tags", v => v.Tags, PaginateFilterOperator.Eq)
			.Filterable("level", v => v.Level, PaginateFilterOperator.Eq)
		);

	});

	private static Task<PaginateQueryException> RejectionOf(string field, string criterion) {
		return Assert.ThrowsAsync<PaginateQueryException>(() => new List<Visit>().AsQueryable()
			.PaginateMapAsync(Query.Filter(field, criterion), Config.Value, visit => visit, ct: TestContext.Current.CancellationToken)
		);
	}

	/// <summary>Runs the pipeline's filter over the exception and returns the <c>detail</c> of its 400.</summary>
	private static async Task<string?> HandleAsync(Pipeline pipeline, IServiceProvider services, Exception exception) {

		var http = new DefaultHttpContext { RequestServices = services };

		if (pipeline == Pipeline.Mvc) {
			var context = new ExceptionContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), []) { Exception = exception };
			new PaginateExceptionFilter().OnException(context);

			return Assert.IsAssignableFrom<ProblemDetails>(Assert.IsType<ObjectResult>(context.Result).Value).Detail;
		}

		object? result = await new PaginateExceptionEndpointFilter().InvokeAsync(new DefaultEndpointFilterInvocationContext(http), _ => throw exception);

		return Assert.IsType<ProblemHttpResult>(result).ProblemDetails.Detail;

	}

	private static async Task<LogEntry> EntryFor(Pipeline pipeline, PaginateQueryException exception) {

		var log = new CapturingLoggerProvider();
		var services = new ServiceCollection();
		services.AddLogging(logging => logging.AddProvider(log).SetMinimumLevel(LogLevel.Trace));
		services.AddControllers();
		await using var provider = services.BuildServiceProvider();

		Assert.Equal(exception.Message, await HandleAsync(pipeline, provider, exception));

		return Assert.Single(log.Entries, entry => entry.Category == "Janzen.Pagination.AspNetCore");

	}

	[Theory]
	[InlineData(Pipeline.Mvc)]
	[InlineData(Pipeline.MinimalApi)]
	public async Task A_rejected_query_is_a_debug_entry_carrying_its_cause(Pipeline pipeline) {

		var rejection = await RejectionOf("id", "$eq:abc");
		var entry = await EntryFor(pipeline, rejection);

		Assert.Equal(LogLevel.Debug, entry.Level);
		Assert.Equal(1, entry.Event.Id);
		Assert.Equal("QueryRejected", entry.Event.Name);
		Assert.Equal("Pagination query rejected with 400: ValueInvalid.", entry.Message);
		Assert.Same(rejection, entry.Exception);
		Assert.IsType<FormatException>(rejection.InnerException);

	}

	/// <summary>
	///     A line break in the request must not start a line of its own in a plain-text log, whether the engine quotes
	///     it (a field name) or the parser does (a value). Everything else the entry says stays readable.
	/// </summary>
	[Theory]
	[InlineData(Pipeline.Mvc, "x\r\nforged", "$eq:1", "Filter for field 'xforged' is not configured.", null)]
	[InlineData(Pipeline.MinimalApi, "x\r\nforged", "$eq:1", "Filter for field 'xforged' is not configured.", null)]
	[InlineData(Pipeline.Mvc, "id", "$eq:x\r\nforged", "Value 'xforged' is not valid for 'id'.", "System.FormatException: The input string 'xforged'")]
	[InlineData(Pipeline.MinimalApi, "id", "$eq:x\r\nforged", "Value 'xforged' is not valid for 'id'.", "System.FormatException: The input string 'xforged'")]
	[InlineData(Pipeline.Mvc, "day", "$eq:x\r\nforged", "Value 'xforged' is not a valid local date.", "NodaTime.Text.UnparsableValueException: ")]
	[InlineData(Pipeline.MinimalApi, "day", "$eq:x\r\nforged", "Value 'xforged' is not a valid local date.", "NodaTime.Text.UnparsableValueException: ")]
	[InlineData(Pipeline.Mvc, "level", "$eq:x\r\nforged", "Value 'xforged' is not valid for 'level'.", "System.ArgumentException: 'xforged' is not a level.")]
	[InlineData(Pipeline.MinimalApi, "level", "$eq:x\r\nforged", "Value 'xforged' is not valid for 'level'.", "System.ArgumentException: 'xforged' is not a level.")]
	public async Task A_line_break_in_the_request_starts_no_line_in_the_log(Pipeline pipeline, string field, string criterion, string message, string? cause) {

		var rejection = await RejectionOf(field, criterion);
		var logged = Assert.IsType<PaginateQueryException>((await EntryFor(pipeline, rejection)).Exception);
		string text = logged.ToString();

		Assert.Equal(message, logged.Message);
		Assert.Equal(rejection.Code, logged.Code);
		Assert.All(text.Split('\n'), line => Assert.Matches("^(Janzen\\.| ---> |   at |   --- |--- |\r?$)", line));

		// The causes keep their type, their order, and the place they were thrown at.
		for (Exception? original = rejection, copy = logged; original is not null; original = original.InnerException, copy = copy.InnerException) {
			Assert.NotNull(copy);
			Assert.Contains($"{original.GetType()}: ", text, StringComparison.Ordinal);
			if (original.StackTrace is { } stackTrace) Assert.Contains(stackTrace, copy.StackTrace, StringComparison.Ordinal);
		}

		if (cause is null) Assert.Null(logged.InnerException);
		else Assert.Contains(cause, text, StringComparison.Ordinal);

	}

	/// <summary>
	///     The line break here is .NET's own or the parser's, and the value held none, so the entry carries the
	///     exception itself, not a copy of it.
	/// </summary>
	[Theory]
	[InlineData(Pipeline.Mvc, "$eq:9")]
	[InlineData(Pipeline.MinimalApi, "$eq:9")]
	[InlineData(Pipeline.Mvc, "$eq:top")]
	[InlineData(Pipeline.MinimalApi, "$eq:top")]
	public async Task A_rejection_that_breaks_its_own_line_is_logged_as_it_is(Pipeline pipeline, string criterion) {

		var rejection = await RejectionOf("level", criterion);

		Assert.Contains('\n', rejection.Message + rejection.InnerException?.Message);
		Assert.Same(rejection, (await EntryFor(pipeline, rejection)).Exception);

	}

	/// <summary>
	///     An application can reject a request with this exception itself, or wrap the engine's. Nothing tells then
	///     whose the line breaks are, so none of them reaches the log.
	/// </summary>
	[Theory]
	[InlineData(Pipeline.Mvc)]
	[InlineData(Pipeline.MinimalApi)]
	public async Task A_rejection_the_application_built_starts_no_line_in_the_log(Pipeline pipeline) {

		var wrapped = await RejectionOf("id", "$eq:x\r\nforged");

		foreach (var rejection in new PaginateQueryException[] {
			new("Bad tenant.", new FormatException("'x\r\nforged' is not a tenant.")),
			new(wrapped.Message, wrapped) { Code = wrapped.Code }
		}) {
			string text = (await EntryFor(pipeline, rejection)).Exception!.ToString();
			Assert.Contains("'xforged'", text, StringComparison.Ordinal);
			Assert.DoesNotContain("\nforged", text, StringComparison.Ordinal);
		}

		var warning = await EntryFor(pipeline, new PaginateQueryException("No parser for 'x\r\nforged'.") { Code = PaginateQueryError.ValueTypeNotSupported });
		Assert.StartsWith("No parser for 'xforged'.", warning.Message, StringComparison.Ordinal);

	}

	/// <summary>A cause is a consumer's exception, so nothing reads it for an entry nobody writes.</summary>
	[Theory]
	[InlineData(Pipeline.Mvc)]
	[InlineData(Pipeline.MinimalApi)]
	public async Task A_cause_is_not_read_when_debug_entries_are_off(Pipeline pipeline) {

		var log = new CapturingLoggerProvider();
		var services = new ServiceCollection();
		services.AddLogging(logging => logging.AddProvider(log).SetMinimumLevel(LogLevel.Information));
		services.AddControllers();
		await using var provider = services.BuildServiceProvider();

		var rejection = await RejectionOf("level", "$eq:unreadable\nforged");

		Assert.IsType<UnreadableException>(rejection.InnerException);
		Assert.Equal("Value 'unreadableforged' is not valid for 'level'.", await HandleAsync(pipeline, provider, rejection));
		Assert.Empty(log.Entries);

	}

	/// <summary>
	///     No value sent with the refused operator can work, so it is the server's mistake. The entry names the
	///     configured field and leaves out what the caller sent.
	/// </summary>
	[Theory]
	[InlineData(Pipeline.Mvc)]
	[InlineData(Pipeline.MinimalApi)]
	public async Task A_filterable_field_nothing_can_parse_is_a_warning(Pipeline pipeline) {

		var entry = await EntryFor(pipeline, await RejectionOf("tags", "$eq:red"));

		Assert.Equal(LogLevel.Warning, entry.Level);
		Assert.Equal(2, entry.Event.Id);
		Assert.Equal("ValueTypeNotSupported", entry.Event.Name);
		Assert.Equal("Filtering values for 'tags' is not supported. The field is declared filterable, but no registered or built-in parser accepts the type this operator needs.", entry.Message);
		Assert.Null(entry.Exception);

	}

	[Theory]
	[InlineData(Pipeline.Mvc)]
	[InlineData(Pipeline.MinimalApi)]
	public async Task An_application_without_logging_answers_the_same_400(Pipeline pipeline) {

		var services = new ServiceCollection();
		services.AddControllers();
		services.RemoveAll<ILoggerFactory>();
		await using var provider = services.BuildServiceProvider();

		Assert.Null(provider.GetService<ILoggerFactory>());
		Assert.Equal("Value 'abc' is not valid for 'id'.", await HandleAsync(pipeline, provider, await RejectionOf("id", "$eq:abc")));

	}

}
