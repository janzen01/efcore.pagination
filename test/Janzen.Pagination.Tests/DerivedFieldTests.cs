using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Janzen.Pagination.Tests;

/// <summary>
///     Fields that are not a plain column: the shapes the recipe on derived values shows, and what a range means on
///     an enum the model stores as text.
/// </summary>
public sealed class DerivedFieldTests(SqliteFixture fixture) : IClassFixture<SqliteFixture> {

	private readonly static PaginateConfig<Product> Config = PaginateConfig<Product>.Create(b => b
		.WithLimits(50, 50)
		.WithTieBreaker(p => p.Id)
		.Filterable("state", p => p.Status == ProductStatus.Draft ? "draft" : p.IsFeatured ? "featured" : "live", PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.Sortable("reviews", p => p.Reviews.Count)
		.Sortable("bestReview", p => p.Reviews.Max(r => (int?)r.Rating))
	);

	private async Task<int[]> Ids(PaginateQuery request) {
		await using var context = fixture.CreateContext();
		var page = await SqliteFixture.Products(context).PageAsync<ProductDto>(request, Config);
		return [.. page.Items.Select(item => item.Id)];
	}

	[Fact]
	public async Task A_condition_filters_and_an_aggregate_sorts_on_the_database() {

		var products = TestData.Products();

		int[] drafts = await Ids(Query.Filter("state", "$in:draft,featured"));
		Assert.Equal(products.Where(p => p.Status == ProductStatus.Draft || p.IsFeatured).Select(p => p.Id).Order(), drafts);

		int[] byCount = await Ids(new PaginateQuery { SortBy = ["reviews:DESC"] });
		Assert.Equal(products.OrderByDescending(p => p.Reviews.Count).ThenBy(p => p.Id).Select(p => p.Id), byCount);

		int[] byBest = await Ids(new PaginateQuery { SortBy = ["bestReview:DESC"] });
		Assert.Equal(products.OrderByDescending(p => p.Reviews.Max(r => (int?)r.Rating)).ThenBy(p => p.Id).Select(p => p.Id), byBest);

	}

	private enum Stage { Draft, InWork, Closed }

	private sealed class Ticket {

		public int Id { get; set; }

		public Stage Stage { get; set; }

	}

	private sealed class TextEnumContext(DbContextOptions<TextEnumContext> options) : DbContext(options) {
		protected override void OnModelCreating(ModelBuilder modelBuilder) { modelBuilder.Entity<Ticket>().Property(ticket => ticket.Stage).HasConversion<string>(); }
	}

	/// <summary>
	///     Not what a caller expects, and nothing in the engine can see the mapping, so the reference documents it.
	///     Should EF Core start to refuse or to order such a comparison by value, this is the test that says so.
	/// </summary>
	[Fact]
	public async Task A_range_on_an_enum_stored_as_text_is_alphabetical() {

		await using var connection = new SqliteConnection("DataSource=:memory:");
		await connection.OpenAsync(TestContext.Current.CancellationToken);
		await using var context = new TextEnumContext(new DbContextOptionsBuilder<TextEnumContext>().UseSqlite(connection).Options);
		await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

		context.AddRange(Enum.GetValues<Stage>().Select(stage => new Ticket { Stage = stage }));
		await context.SaveChangesAsync(TestContext.Current.CancellationToken);

		var config = PaginateConfig<Ticket>.Create(b => b
			.WithLimits(50, 50)
			.WithTieBreaker(ticket => ticket.Id)
			.Filterable("stage", ticket => ticket.Stage, PaginateFilterOperator.GreaterThan)
		);

		var page = await context.Set<Ticket>().PaginateSelectAsync(Query.Filter("stage", "$gt:Draft"), config, ticket => ticket.Stage, ct: TestContext.Current.CancellationToken);

		// By value InWork and Closed.
		Assert.Equal(Stage.InWork, Assert.Single(page.Items));

	}

}
