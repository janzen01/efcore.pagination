using Microsoft.EntityFrameworkCore.Diagnostics;

using System.Data.Common;
using System.Linq.Expressions;

namespace Janzen.Pagination.Tests;

/// <summary>
///     A canceled token faults the read with <see cref="OperationCanceledException" /> — it does not become a
///     <see cref="PaginateQueryException" />, a <c>400</c> or an empty page.
///     <para>
///         The engine checks the token in several places, and a token canceled beforehand does not tell which of
///         them refused the read. Whether the database gets the token at all has a test of its own.
///     </para>
///     This class mutates no process-wide static, so it needs no collection (guardrail G1).
/// </summary>
public sealed class CancellationTests(SqliteFixture fixture) : IClassFixture<SqliteFixture> {

	[Fact]
	public async Task A_canceled_token_faults_the_database_leg() {

		await using var context = fixture.CreateContext();

		using var cts = new CancellationTokenSource();
		await cts.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SqliteFixture.Products(context).PaginateAsync<Product, ProductDto>(new PaginateQuery(), TestData.Config, null, cts.Token));

	}

	[Fact]
	public async Task Every_statement_receives_the_callers_token() {

		using var cts = new CancellationTokenSource();
		var recorder = new TokenRecorder();
		await using var context = fixture.CreateInterceptedContext(recorder);
		var products = SqliteFixture.Products(context);
		var unlimited = PaginateConfig<Product>.Create(b => b.WithLimits(3, 50).WithTieBreaker(p => p.Id).AllowUnlimited(8));

		await products.PaginateAsync<Product, ProductDto>(new PaginateQuery(), TestData.Config, null, cts.Token);
		await products.PaginateSelectAsync(new PaginateQuery(), TestData.Config, p => p.Name, null, cts.Token);
		await products.PaginateSelectMapAsync(new PaginateQuery(), TestData.Config, p => p.Name, name => name.Length, null, cts.Token);
		await products.PaginateMapAsync(new PaginateQuery(), TestData.Config, p => p.Name, null, cts.Token);
		await products.PaginateAsync<Product, ProductDto>(new PaginateQuery { Limit = PaginateQuery.UnlimitedLimit }, unlimited, null, cts.Token);

		// The tokens are compared, not the outcome of a canceled read: the engine checks the token again after the
		// count and after the rows, so a canceled read ends in the same exception whether or not it was passed on.
		// Nine statements: a count and a page for each entry point, and limit=-1, which needs no count.
		Assert.Equal(Enumerable.Repeat(cts.Token, 9), recorder.Tokens);

	}

	[Fact]
	public async Task A_canceled_token_faults_the_in_memory_leg() {
		using var cts = new CancellationTokenSource();
		await cts.CancelAsync();

		// A token canceled beforehand faults this leg too. The test does not pin which check refuses it.
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TestData.Products().AsQueryable().PaginateAsync<Product, ProductDto>(new PaginateQuery(), TestData.Config, null, cts.Token));
	}

	[Fact]
	public async Task A_canceled_token_wins_over_an_invalid_request() {

		using var cts = new CancellationTokenSource();
		await cts.CancelAsync();

		// page=0 is refused by the composer, which ran as the method's first statement -- so a caller who had
		// already gone away used to be answered with a client error for a request nobody was waiting for.
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TestData.Products().AsQueryable().PaginateAsync<Product, ProductDto>(new PaginateQuery { Page = 0 }, TestData.Config, null, cts.Token));

	}

	[Fact]
	public async Task A_token_canceled_while_the_rows_are_read_stops_the_post_map() {

		using var cts = new CancellationTokenSource();

		int postMapCalls = 0;

		// The selector runs during enumeration, so the token is canceled after the rows are in memory but before
		// postMap sees them -- the one window the engine never looked at, and the one where a consumer delegate
		// runs over up to UnlimitedMaxRows + 1 rows with no client left to read the answer.
		Expression<Func<Product, Product>> selector = product => CancelAndPass(cts, product);
		Func<Product, ProductDto> postMap = product => {
			postMapCalls++;
			return new ProductDto(product.Id, product.Name, product.Status, product.Rank);
		};

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TestData.Products().AsQueryable().PaginateSelectMapAsync(new PaginateQuery(), TestData.Config, selector, postMap, null, cts.Token));

		Assert.Equal(0, postMapCalls);

	}

	private static Product CancelAndPass(CancellationTokenSource cts, Product product) {
		cts.Cancel();
		return product;
	}

	// The count is read through a data reader as well, so this one override sees both statements of a page.
	private sealed class TokenRecorder : DbCommandInterceptor {

		public List<CancellationToken> Tokens { get; } = [];

		public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
			DbCommand command,
			CommandEventData eventData,
			InterceptionResult<DbDataReader> result,
			CancellationToken cancellationToken = default
		) {
			Tokens.Add(cancellationToken);
			return ValueTask.FromResult(result);
		}

	}

}
