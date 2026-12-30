namespace Janzen.Pagination.Tests;

/// <summary>The five ceilings that bound how expensive one request can be.</summary>
public sealed class GuardTests(SqliteFixture fixture) : IClassFixture<SqliteFixture> {

	private static PaginateConfig<Product> WithGuards(
		int maxFilterValues = 100,
		int maxFilterConditions = 20,
		int maxSortFields = 5,
		int maxSearchLength = 256
	) {
		return PaginateConfig<Product>.Create(b => b
			.WithLimits(50, 50)
			.WithGuards(maxFilterValues, maxFilterConditions, maxSortFields, maxSearchLength)
			.Sortable("id", p => p.Id)
			.Sortable("rank", p => p.Rank)
			.WithTieBreaker(p => p.Id)
			.Searchable("name", p => p.Name)
			.Filterable("id", p => p.Id, PaginateFilterOperator.In, PaginateFilterOperator.Eq)
			.Filterable("rank", p => p.Rank, PaginateFilterOperator.Eq, PaginateFilterOperator.GreaterThan)
			.Filterable("name", p => p.Name, PaginateFilterOperator.ILike)
		);
	}

	private async Task<string> Rejects(PaginateQuery request, PaginateConfig<Product> config) {
		await using var context = fixture.CreateContext();
		return await Assertions.RejectsAsync(() => SqliteFixture.Products(context).PageAsync<ProductDto>(request, config));
	}

	[Fact]
	public async Task Too_many_values_in_one_filter_is_rejected() {
		Assert.Equal("Filter 'id' accepts at most 2 values.", await Rejects(Query.Filter("id", "$in:1,2,3"), WithGuards(maxFilterValues: 2)));
	}

	// --- $contains over collections, counted together ----------------------------------------------------

	private static PaginateConfig<Product> WithContainsLimit(PaginateContainsLimit? limit) {
		return PaginateConfig<Product>.Create(b => {
			b.WithLimits(50, 50)
				.WithGuards(maxFilterValues: 3)
				.WithTieBreaker(p => p.Id)
				.Filterable("tags", p => p.Tags, PaginateFilterOperator.Contains)
				.Filterable("labels", p => p.Tags, PaginateFilterOperator.Contains)
				.Filterable("name", p => p.Name, PaginateFilterOperator.Contains)
				.Filterable("rank", p => p.Rank, PaginateFilterOperator.In);
			if (limit is { } value) b.WithContainsLimit(value);
		});
	}

	private static PaginateQuery Filters(params (string Field, string[] Criteria)[] filters) {
		return new PaginateQuery { Filters = filters.ToDictionary(filter => filter.Field, IReadOnlyList<string> (filter) => filter.Criteria) };
	}

	private const string TooManyContainsValues = "Too many '$contains' values; at most 3 are allowed in one request.";

	[Fact]
	public async Task Contains_values_are_added_up_over_criteria_and_fields() {

		var config = WithContainsLimit(null);

		Assert.Equal(TooManyContainsValues, await Rejects(Query.Filter("tags", "$contains:a,b", "$contains:c,d"), config));
		Assert.Equal(TooManyContainsValues, await Rejects(Query.Filter("tags", "$contains:a,b", "$or:$not:$contains:c,d"), config));
		Assert.Equal(TooManyContainsValues, await Rejects(Filters(("tags", ["$contains:a,b"]), ("labels", ["$contains:c,d"])), config));

		// A repeated value is one condition in the query and still two values in the request.
		Assert.Equal(TooManyContainsValues, await Rejects(Query.Filter("tags", "$contains:a,a", "$contains:a,a"), config));

		// One list that is too long on its own is still reported by its field.
		Assert.Equal("Filter 'tags' accepts at most 3 values.", await Rejects(Query.Filter("tags", "$contains:a,b,c,d"), config));

	}

	[Fact]
	public async Task Only_contains_on_a_collection_is_added_up() {

		await using var context = fixture.CreateContext();

		// Three values on the collections, which is the limit; the others are counted per criterion.
		var request = Filters(
			("tags", ["$contains:red", "$contains:small"]),
			("labels", ["$contains:red"]),
			("name", ["$contains:e", "$or:$contains:i", "$or:$contains:o"]),
			("rank", ["$in:10,20,30", "$or:$in:40,50,60"])
		);

		Assertions.HasIds(await SqliteFixture.Products(context).PageAsync<ProductDto>(request, WithContainsLimit(PaginateContainsLimit.PerRequest)), 1);

	}

	[Fact]
	public async Task Contains_can_be_counted_per_criterion_instead() {

		await using var context = fixture.CreateContext();
		var config = WithContainsLimit(PaginateContainsLimit.PerCriterion);

		Assertions.HasIds(await SqliteFixture.Products(context).PageAsync<ProductDto>(Query.Filter("tags", "$contains:red,small", "$contains:small,red"), config), 1);
		Assert.Equal("Filter 'tags' accepts at most 3 values.", await Rejects(Query.Filter("tags", "$contains:a,b,c,d"), config));

	}

	[Fact]
	public async Task Contains_can_be_left_uncounted_while_other_lists_stay_bounded() {

		await using var context = fixture.CreateContext();
		var config = WithContainsLimit(PaginateContainsLimit.None);

		Assertions.HasIds(await SqliteFixture.Products(context).PageAsync<ProductDto>(Query.Filter("tags", "$contains:red,small,red,small", "$contains:red"), config), 1);
		Assert.Equal("Filter 'rank' accepts at most 3 values.", await Rejects(Query.Filter("rank", "$in:1,2,3,4"), config));

	}

	/// <summary>What the defaults used to allow and SQLite answers with "Expression tree is too large".</summary>
	[Fact]
	public async Task The_defaults_refuse_what_sqlite_cannot_run() {

		var config = PaginateConfig<Product>.Create(b => b.WithLimits(50, 50).WithTieBreaker(p => p.Id).Filterable("tags", p => p.Tags, PaginateFilterOperator.Contains));
		string[] criteria = [.. Enumerable.Repeat("$contains:" + string.Join(',', Enumerable.Range(1, 100)), 20)];

		Assert.Equal("Too many '$contains' values; at most 100 are allowed in one request.", await Rejects(Query.Filter("tags", criteria), config));

	}

	[Fact]
	public async Task Too_many_filter_conditions_is_rejected() {
		Assert.Equal(
			"Too many filter conditions; at most 2 are allowed.",
			await Rejects(Query.Filter("id", "$eq:1", "$or:$eq:2", "$or:$eq:3"), WithGuards(maxFilterConditions: 2))
		);
	}

	[Fact]
	public async Task Exactly_the_allowed_number_of_filter_conditions_runs() {
		await using var context = fixture.CreateContext();
		var page = await SqliteFixture.Products(context).PageAsync<ProductDto>(Query.Filter("id", "$eq:1", "$or:$eq:2"), WithGuards(maxFilterConditions: 2));

		Assertions.HasIds(page, 1, 2);
	}

	[Fact]
	public async Task Filter_conditions_are_counted_across_fields_not_per_field() {

		var request = new PaginateQuery {
			Filters = new Dictionary<string, IReadOnlyList<string>> {
				["id"] = ["$eq:1", "$or:$eq:2"],
				["rank"] = ["$gt:0"]
			}
		};

		Assert.Equal("Too many filter conditions; at most 2 are allowed.", await Rejects(request, WithGuards(maxFilterConditions: 2)));

	}

	[Fact]
	public async Task Too_many_sort_fields_is_rejected() {
		Assert.Equal("Too many sort fields; at most 1 are allowed.", await Rejects(Query.Sort("rank:ASC", "id:DESC"), WithGuards(maxSortFields: 1)));
	}

	[Fact]
	public async Task Exactly_the_allowed_number_of_sort_fields_runs() {
		await using var context = fixture.CreateContext();
		var page = await SqliteFixture.Products(context).PageAsync<ProductDto>(Query.Sort("rank:DESC", "id:ASC"), WithGuards(maxSortFields: 2));

		Assertions.HasIds(page, 8, 7, 6, 5, 4, 3, 2, 1);
	}

	[Fact]
	public async Task Too_long_a_search_term_is_rejected() {
		Assert.Equal("Search term must not exceed 3 characters.", await Rejects(Query.Search("abcd"), WithGuards(maxSearchLength: 3)));
	}

	[Fact]
	public async Task A_term_and_a_pattern_of_exactly_the_allowed_length_run() {

		await using var context = fixture.CreateContext();
		var products = SqliteFixture.Products(context);
		var config = WithGuards(maxSearchLength: 6);

		Assertions.HasIds(await products.PageAsync<ProductDto>(Query.Search("widget"), config), 1);
		Assertions.HasIds(await products.PageAsync<ProductDto>(Query.Filter("name", "$ilike:widget"), config), 1);

	}

	[Fact]
	public void Defaults_apply_when_guards_are_not_configured() {

		var config = TestData.Config;

		Assert.Equal(100, config.MaxFilterValues);
		Assert.Equal(PaginateContainsLimit.PerRequest, config.ContainsLimit);
		Assert.Equal(20, config.MaxFilterConditions);
		Assert.Equal(5, config.MaxSortFields);
		Assert.Equal(256, config.MaxSearchLength);

	}

}
