using Microsoft.EntityFrameworkCore;

namespace Janzen.Pagination.Tests;

/// <summary>The four entry points, and the rules the automatic projection follows when it builds a DTO.</summary>
public sealed class ProjectionTests(SqliteFixture fixture) : IClassFixture<SqliteFixture> {

	/// <summary>
	///     A DTO the builder rejects must reach the caller as the engine's own exception. The projection is
	///     cached, and caching it in a plain static field initializer would have wrapped this in
	///     <see cref="TypeInitializationException" /> instead.
	/// </summary>
	private static async Task<string> RejectionMessage(Func<Task> act) {
		return (await Assert.ThrowsAsync<InvalidOperationException>(act)).Message;
	}

	[Fact]
	public async Task Auto_projection_maps_constructor_parameters_by_name() {

		await using var context = fixture.CreateContext();

		var page = await SqliteFixture.Products(context).PageAsync<ProductDto>(Query.Filter("id", "$eq:1"));

		var dto = Assert.Single(page.Items);
		Assert.Equal(1, dto.Id);
		Assert.Equal("Widget", dto.Name);
		Assert.Equal(ProductStatus.Active, dto.Status);
		Assert.Equal(10, dto.Rank);

	}

	[Fact]
	public async Task Auto_projection_recurses_into_a_nested_dto_and_propagates_null() {

		await using var context = fixture.CreateContext();

		var page = await SqliteFixture.Products(context).PageAsync<ProductWithCategoryDto>(Query.Filter("id", "$in:1,5"));

		Assert.Equal("Electronics", page.Items[0].Category?.Name);
		Assert.Null(page.Items[1].Category);

	}

	[Fact]
	public async Task Auto_projection_rejects_an_untranslatable_member_pair() {
		await using var context = fixture.CreateContext();

		string message = await RejectionMessage(() => SqliteFixture.Products(context).PageAsync<UnprojectableDto>(new PaginateQuery()));

		Assert.Equal("Cannot automatically project 'Product.Name' from 'String' to 'Int32'.", message);
	}

	[Fact]
	public async Task Auto_projection_rejects_a_parameter_with_no_matching_member() {
		await using var context = fixture.CreateContext();

		string message = await RejectionMessage(() => SqliteFixture.Products(context).PageAsync<MissingMemberDto>(new PaginateQuery()));

		Assert.Equal("Cannot automatically project 'Product' because source type 'Product' has no public member named 'Nonexistent'.", message);
	}

	[Fact]
	public async Task Auto_projection_rejects_a_nullable_source_for_a_non_nullable_parameter() {
		await using var context = fixture.CreateContext();

		string message = await RejectionMessage(() => SqliteFixture.Products(context).PageAsync<NonNullableCategoryDto>(new PaginateQuery()));

		Assert.Equal("Cannot automatically project nullable source 'Product.Category' into non-nullable target parameter 'Category'.", message);
	}

	[Fact]
	public async Task A_selector_may_aggregate_and_pull_a_sub_collection() {

		await using var context = fixture.CreateContext();

		var page = await SqliteFixture.Products(context).PageSelectAsync(
			Query.Filter("id", "$eq:1"),
			p => new ProductSummary(p.Id, p.Name, p.Reviews.Count, p.Reviews.Select(r => new ReviewDto(r.Id, r.Reviewer, r.Rating)).ToList())
		);

		var summary = Assert.Single(page.Items);
		Assert.Equal(3, summary.ReviewCount);
		Assert.Equal(3, summary.Reviews.Count);

	}

	[Fact]
	public async Task A_post_map_finishes_the_page_in_memory() {

		await using var context = fixture.CreateContext();

		var page = await SqliteFixture.Products(context).PageSelectMapAsync(
			Query.Filter("id", "$in:1,3"),
			p => new { p.Id, Sum = p.Reviews.Sum(r => r.Rating), Count = p.Reviews.Count },
			// The guard is why this cannot be a selector: EF has nothing to translate a divide-by-zero
			// check plus rounding into.
			row => new { row.Id, Average = row.Count == 0 ? (double?)null : Math.Round(row.Sum / (double)row.Count, 1) }
		);

		Assert.Equal(4.0, page.Items[0].Average);
		Assert.Null(page.Items[1].Average);

	}

	[Fact]
	public async Task A_selector_narrows_the_select_to_the_columns_it_names() {

		List<string> executedSql = [];
		await using var context = fixture.CreateLoggingContext(executedSql);

		await SqliteFixture.Products(context).PageSelectAsync(Query.Filter("id", "$eq:1"), p => new CategoryDto(p.Id, p.Name));

		// PaginateSelectAsync's remarks promise "one query whose SELECT contains only the referenced columns
		// (unused columns, e.g., a large jsonb, stay out)". That is a performance contract a consumer chooses
		// this entry point for, and the materialized values are identical whether it holds or the provider
		// falls back to fetching the whole row — so only the emitted SQL can tell.
		string page = Assert.Single(executedSql, sql => sql.Contains("LIMIT", StringComparison.Ordinal));

		Assert.Contains("\"Name\"", page, StringComparison.Ordinal);
		Assert.DoesNotContain("\"Tags\"", page, StringComparison.Ordinal);
		Assert.DoesNotContain("\"Warranty\"", page, StringComparison.Ordinal);

	}

	[Fact]
	public async Task A_sub_collection_projection_costs_one_page_query() {

		List<string> executedSql = [];
		await using var context = fixture.CreateLoggingContext(executedSql);

		await SqliteFixture.Products(context).PageSelectAsync(
			Query.Filter("id", "$in:1,2"),
			p => new ProductSummary(p.Id, p.Name, p.Reviews.Count, p.Reviews.Select(r => new ReviewDto(r.Id, r.Reviewer, r.Rating)).ToList())
		);

		// The count, then the page — two commands for two rows, and the same two for two hundred. A regression
		// to a per-row or split fetch of Reviews leaves every asserted value correct and shows up only here.
		Assert.Equal(2, executedSql.Count(entry => entry.Contains("Executed DbCommand", StringComparison.Ordinal)));

	}

	[Fact]
	public async Task Map_materializes_columns_but_not_navigations() {

		await using var context = fixture.CreateContext();

		var page = await SqliteFixture.Products(context).PageMapAsync(
			Query.Filter("id", "$eq:1"),
			p => new { p.Name, ReviewCount = p.Reviews.Count }
		);

		var row = Assert.Single(page.Items);
		Assert.Equal("Widget", row.Name);
		// "Materializes the full entity" means its columns. Navigations are not included, so a mapper that
		// needs them has to Include them on the source query first.
		Assert.Equal(0, row.ReviewCount);

	}

	[Fact]
	public async Task Map_reads_a_tracking_source_without_tracking_it() {

		await using var context = fixture.CreateContext();

		var page = await context.Products.AsTracking().PageMapAsync(Query.Filter("id", "$in:1,2"), p => p.Id);

		// Tracked, an entity the projector changes would be written back by the caller's next SaveChanges.
		Assert.Equal([1, 2], page.Items);
		Assert.Empty(context.ChangeTracker.Entries());

	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Select_leaves_the_entities_its_selector_returns_tracked(bool postMapped) {

		await using var context = fixture.CreateContext();
		var products = context.Products.AsTracking();
		var request = Query.Filter("id", "$in:1,2");

		var page = postMapped
			? await products.PageSelectMapAsync(request, p => p, p => p)
			: await products.PageSelectAsync(request, p => p);

		// The counterpart of the test above: these two read the query as the caller composed it, so an entity handed
		// back can be changed and saved. Reading them untracked would drop such a change without a word.
		Assert.Equal(page.Items, context.ChangeTracker.Entries<Product>().Select(entry => entry.Entity).OrderBy(p => p.Id));

	}

}
