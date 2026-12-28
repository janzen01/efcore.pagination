using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

using System.Data.Common;

namespace Janzen.Pagination.Tests.Support;

public sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options) {
	public DbSet<Product> Products => Set<Product>();

	public DbSet<Category> Categories => Set<Category>();

	public DbSet<Review> Reviews => Set<Review>();
}

/// <summary>
///     A SQLite in-memory database seeded once per test class. This is the leg that exercises the engine's
///     <c>UseDatabaseFunctions</c> path — real SQL translation, <c>EF.Functions.Like</c>, and <c>EF.Parameter</c> —
///     which an <see cref="IQueryable" /> over a list cannot reach.
/// </summary>
/// <remarks>
///     Two provider limits shape what may be asserted here, and neither is the library's doing (both reproduce
///     with a plain <c>Where</c> and no engine involved):
///     <list type="bullet">
///         <item>EF Core's SQLite provider cannot translate <c>DateTimeOffset</c> comparisons at all, so every
///         date filter lives in <see cref="InMemoryTests" />.</item>
///         <item>Decimals are stored as TEXT and compare lexically, so <c>Price</c> is only ever tested for
///         equality — ordering and ranges use <c>Rank</c>.</item>
///     </list>
/// </remarks>
public class SqliteFixture : IAsyncLifetime {

	private SqliteConnection _connection = null!;
	private DbContextOptions<TestDbContext> _options = null!;

	/// <summary>What the database is seeded with. A derived fixture adds the rows its own tests need.</summary>
	protected virtual List<Product> Rows => TestData.Products();

	public async ValueTask InitializeAsync() {

		// The :memory: database lives as long as its connection, so the fixture owns one for its lifetime.
		_connection = new SqliteConnection("Filename=:memory:");
		await _connection.OpenAsync();

		_options = Options();

		await using var context = CreateContext();
		await context.Database.EnsureCreatedAsync();
		context.Products.AddRange(Rows);
		await context.SaveChangesAsync();

	}

	public TestDbContext CreateContext() { return new TestDbContext(_options); }

	/// <summary>A context that appends every executed command's SQL to <paramref name="executedSql" />.</summary>
	public TestDbContext CreateLoggingContext(ICollection<string> executedSql) { return new TestDbContext(Options(builder => builder.LogTo(line => executedSql.Add(line), [RelationalEventId.CommandExecuted]))); }

	/// <summary>
	///     A context whose commands wait for <paramref name="release" /> before they run. SQLite's async API completes
	///     synchronously, so without this no <c>await</c> in the engine ever yields and a test about where its
	///     continuations resume would pass whatever the engine did.
	/// </summary>
	public TestDbContext CreateYieldingContext(Task release) { return CreateInterceptedContext(new YieldingInterceptor(release)); }

	/// <summary>A context whose commands pass through <paramref name="interceptor" />.</summary>
	public TestDbContext CreateInterceptedContext(IInterceptor interceptor) { return new TestDbContext(Options(builder => builder.AddInterceptors(interceptor))); }

	// Every context of this fixture shares one connection and one warning policy; the variants only add to it.
	private DbContextOptions<TestDbContext> Options(Action<DbContextOptionsBuilder<TestDbContext>>? extend = null) {

		var builder = new DbContextOptionsBuilder<TestDbContext>()
			.UseSqlite(_connection)
			// Price exists for equality only; SQLite compares decimals lexically, so nothing orders or
			// ranges over it and the warning about that is noise here.
			.ConfigureWarnings(w => w.Ignore(SqliteEventId.CompositeKeyWithValueGeneration));

		extend?.Invoke(builder);
		return builder.Options;

	}

	/// <summary>A fresh, untracked query root — every test starts from the same eight rows.</summary>
	public static IQueryable<Product> Products(TestDbContext context) { return context.Products.AsNoTracking(); }

	public async ValueTask DisposeAsync() { await _connection.DisposeAsync(); }

	// Yielding is not enough: ForceYielding suspended the command, but the pool could run the query to completion
	// before the caller's thread reached the engine's await, which then found a finished task and carried on in
	// the caller's context. A gate the test opens only after the engine has returned to it cannot be won that way.
	private sealed class YieldingInterceptor : DbCommandInterceptor {

		private readonly Task _release;

		public YieldingInterceptor(Task release) { _release = release; }

		public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
			DbCommand command,
			CommandEventData eventData,
			InterceptionResult<DbDataReader> result,
			CancellationToken cancellationToken = default
		) {
			await _release.ConfigureAwait(false);
			return result;
		}

		public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
			DbCommand command,
			CommandEventData eventData,
			InterceptionResult<object> result,
			CancellationToken cancellationToken = default
		) {
			await _release.ConfigureAwait(false);
			return result;
		}

	}

}
