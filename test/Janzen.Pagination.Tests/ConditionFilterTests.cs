using Janzen.Pagination.EntityFrameworkCore.Like;

using Microsoft.EntityFrameworkCore;

namespace Janzen.Pagination.Tests;

/// <summary>
///     Filters a configuration writes as a condition. The shared cases run in memory and on SQLite here, and on PostgreSQL in
///     <see cref="PostgreSqlLegTests" />.
/// </summary>
public sealed class ConditionFilterTests(SqliteFixture fixture) : IClassFixture<SqliteFixture> {

	// Captured by a condition below, as a service's own field would be.
	private readonly static string Reviewer = "ann";

	internal static PaginateConfig<Product> Config(Action<PaginateConfigBuilder<Product>>? configure = null) {

		string reviewer = Reviewer;

		return PaginateConfig<Product>.Create(b => {
			b.WithLimits(50, 50)
				.WithTieBreaker(p => p.Id)
				.FilterableWhere<string>("text", (p, value) => PaginateFunctions.Matches(p.Name, value) || PaginateFunctions.Matches(p.Description, value) || PaginateFunctions.Matches(p.Category!.Name, value))
				.FilterableWhere<int>("stars", (p, stars) => p.Reviews.Any(r => r.Reviewer == reviewer && r.Rating == stars))
				.FilterableWhere<int?>("retiredIn", (p, year) => p.RetiredOn!.Value.Year == year)
				.FilterableWhere<string>("tagged", (p, tag) => p.Tags.Contains(tag));
			configure?.Invoke(b);
		});

	}

	/// <summary>Rows 2 and 5 have no description, and row 5 no category. Field, criteria, ids.</summary>
	public static TheoryData<string, string[], int[]> Cases => new() {
		{ "text", ["$eq:wid"], [1, 2] },
		{ "text", ["$eq:electronics"], [1, 2, 6] },
		{ "text", ["$not:$eq:wid"], [3, 4, 5, 6, 7, 8] },
		{ "text", ["$eq:wid", "$or:$eq:pie"], [1, 2, 8] },
		{ "text", ["$eq:wid", "$eq:basic"], [1] },
		{ "text", ["$eq:50%"], [4] },
		{ "text", ["$eq:%"], [4] },
		// Row 1 has a review by ann with five stars and one by bob with three: both halves have to hold for one review.
		{ "stars", ["$eq:5"], [1] },
		{ "stars", ["$eq:3"], [] },
		{ "stars", ["$not:$eq:5"], [2, 3, 4, 5, 6, 7, 8] },
		{ "tagged", ["$eq:red"], [1, 2] }
	};

	private static async Task<PaginateQueryException> Rejects(string field, string criterion, PaginateConfig<Product>? config = null) {
		return await Assert.ThrowsAsync<PaginateQueryException>(() => TestData.Products().AsQueryable().PageAsync<ProductDto>(Query.Filter(field, criterion), config ?? Config()));
	}

	private string Statement(PaginateQuery request, PaginateConfig<Product> config) {
		using var context = fixture.CreateContext();
		return SqlText.Statement(SqliteFixture.Products(context).ApplyPaginateFilters(request, config).Query.ToQueryString());
	}

	[Theory]
	[MemberData(nameof(Cases))]
	public async Task A_condition_filters_like_any_other_field(string field, string[] criteria, int[] expected) {

		var request = Query.Filter(field, criteria);

		Assertions.HasIds(await TestData.Products().AsQueryable().PageAsync<ProductDto>(request, Config()), expected);

		await using var context = fixture.CreateContext();
		Assertions.HasIds(await SqliteFixture.Products(context).PageAsync<ProductDto>(request, Config()), expected);

	}

	[Fact]
	public async Task A_nullable_value_type_is_read_as_the_value_in_it() {
		await using var context = fixture.CreateContext();
		Assertions.HasIds(await SqliteFixture.Products(context).PageAsync<ProductDto>(Query.Filter("retiredIn", "$eq:2026"), Config()), 6);
		Assert.Equal(typeof(int), Config().FilterableFields.Single(field => field.Name == "retiredIn").Type);
	}

	[Fact]
	public void The_value_travels_as_a_parameter() {
		Assert.DoesNotContain("green", Statement(Query.Filter("tagged", "$eq:green"), Config()), StringComparison.Ordinal);
		Assert.DoesNotContain("wid", Statement(Query.Filter("text", "$eq:wid"), Config()), StringComparison.Ordinal);
	}

	[Fact]
	public void Matches_uses_the_strategy_of_the_configuration() {

		var upper = PaginateLikeStrategy.Create((text, pattern) => EF.Functions.Like(text.ToUpper(), pattern.ToUpper(), @"\"));

		Assert.Contains("upper(\"p\".\"Name\") LIKE upper(", Statement(Query.Filter("text", "$eq:wid"), Config(b => b.WithLikeStrategy(upper))), StringComparison.Ordinal);

	}

	[Fact]
	public async Task Only_equality_is_granted() {

		Assert.Equal([PaginateFilterOperator.Eq], Config().FilterableFields.Single(field => field.Name == "text").Operators);
		Assert.Equal(PaginateQueryError.FilterOperatorNotAllowed, (await Rejects("text", "$ilike:wid")).Code);
		Assert.Equal("Filter 'stars' does not support operator '$gt'.", (await Rejects("stars", "$gt:3")).Message);

	}

	[Fact]
	public async Task A_value_the_type_cannot_hold_is_the_usual_rejection() {
		Assert.Equal("Value 'many' is not valid for 'stars'.", (await Rejects("stars", "$eq:many")).Message);
		Assert.Equal(PaginateQueryError.ValueEmpty, (await Rejects("stars", "$eq:")).Code);
	}

	[Fact]
	public async Task A_text_is_measured_and_the_minimum_applies_where_it_is_a_search_term() {

		var config = Config(b => b.WithMinSearchLength(4).WithGuards(maxSearchLength: 10));

		Assert.Equal("Filter 'text' pattern must be at least 4 characters.", (await Rejects("text", "$eq:wid", config)).Message);
		Assert.Equal("Filter 'text' pattern must not exceed 10 characters.", (await Rejects("text", "$eq:widgetwidget", config)).Message);

		// Compared as a whole value, so a short one is no reason to read every row.
		Assertions.HasIds(await TestData.Products().AsQueryable().PageAsync<ProductDto>(Query.Filter("tagged", "$eq:red"), config), 1, 2);
		Assert.Equal(PaginateQueryError.FilterPatternTooShort, (await Rejects("tagged", "$eq:", config)).Code);
		Assert.Equal(PaginateQueryError.FilterPatternTooLong, (await Rejects("tagged", "$eq:widgetwidget", config)).Code);

	}

	[Fact]
	public void Configuration_mistakes_are_refused_while_it_is_built() {

		string changed = Assert.Throws<InvalidOperationException>(() => Config(b => b.FilterableWhere<int>("rank", (p, value) => PaginateFunctions.Matches(p.Name, value.ToString())))).Message;
		Assert.Contains("in field 'rank' takes the condition's own value parameter 'value'", changed, StringComparison.Ordinal);

		string days = Assert.Throws<InvalidOperationException>(() => Config(b => b.FilterableWhere<DateTimeOffset>("since", (p, from) => p.CreatedAt >= from).WholeDays())).Message;
		Assert.StartsWith("WholeDays has nothing to change in 'since'", days, StringComparison.Ordinal);

	}

}
