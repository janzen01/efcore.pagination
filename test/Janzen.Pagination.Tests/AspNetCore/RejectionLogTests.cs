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
using NodaTime.Text;

namespace Janzen.Pagination.Tests.AspNetCore;

/// <summary>
///     What a rejected query leaves in the server's log. The exceptions are the engine's own, handed to each
///     filter; that the entries survive a real host is <see cref="MvcPipelineTests" />' half.
/// </summary>
public sealed class RejectionLogTests {

	public enum Pipeline { Mvc, MinimalApi }

	public sealed record Visit(int Id, LocalDate Day, List<string> Tags);

	// Lazy, because the NodaTime registration has to land before the configuration is built.
	private readonly static Lazy<PaginateConfig<Visit>> Config = new(() => {

		PaginateNodaTime.Register();

		return PaginateConfig<Visit>.Create(b => b
			.WithLimits(50, 50)
			.WithTieBreaker(v => v.Id)
			.Filterable("id", v => v.Id, PaginateFilterOperator.Eq)
			.Filterable("day", v => v.Day, PaginateFilterOperator.Eq)
			.Filterable("tags", v => v.Tags, PaginateFilterOperator.Eq)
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
	///     The inner exception belongs to the parser and quotes the value as it was sent, line breaks included,
	///     while the outer message is stripped of them. The documentation tells a reader to escape the entry
	///     because of this difference.
	/// </summary>
	[Theory]
	[InlineData(Pipeline.Mvc)]
	[InlineData(Pipeline.MinimalApi)]
	public async Task The_logged_cause_quotes_the_value_as_it_was_sent(Pipeline pipeline) {
		var entry = await EntryFor(pipeline, await RejectionOf("day", "$eq:x\r\nforged"));

		Assert.Equal("Value 'xforged' is not a valid local date.", entry.Exception!.Message);
		Assert.Contains("x\r\nforged", Assert.IsType<UnparsableValueException>(entry.Exception.InnerException).Message, StringComparison.Ordinal);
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
		Assert.Equal("Filtering values for 'tags' is not supported. The field is declared filterable, but nothing can parse its type.", entry.Message);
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
