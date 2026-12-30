using Microsoft.EntityFrameworkCore;

namespace Janzen.Pagination.Tests;

/// <summary>
///     A search read word by word, and the two kinds of searchable field that are not a text: a whole value and a condition of
///     the configuration's own. The shared cases run in memory and on SQLite here, and on PostgreSQL in
///     <see cref="PostgreSqlLegTests" />.
/// </summary>
[Collection("ConfigDefaults")]
public sealed class SearchModeTests(SqliteFixture fixture) : IClassFixture<SqliteFixture>, IDisposable {

	private readonly PaginateConfigDefaults _previous = PaginateConfigDefaults.Shared;

	public void Dispose() { PaginateConfigDefaults.Shared = _previous; }

	/// <summary>Row 5 has no category, and only rows 1 and 2 have a review. Term, ids.</summary>
	public static TheoryData<string, int[]> WordCases => new() {
		// One word in the name, the other in the description, in either order.
		{ "wid basic", [1] },
		{ "basic wid", [1] },
		{ "apple food", [7, 8] },
		{ "gizmo food", [] },
		{ " apple \t　pie ", [8] },
		{ "widget widget", [1] },
		{ "wid electronics ann", [1, 2] },
		{ "wid 10", [1] },
		{ "10", [1] },
		{ "50", [4, 5] },
		{ "50% off", [4] },
		{ "a_b", [5] },
		{ "widget 20", [] }
	};

	/// <summary>Field, term, ids.</summary>
	public static TheoryData<string, string, int[]> ValueCases => new() {
		{ "rank", "30", [3] },
		{ "rank", "3", [] },
		{ "rank", "99999999999", [] },
		{ "status", "draft", [3, 5] },
		{ "externalId", "00000000-0000-0000-0000-000000000003", [3] },
		{ "price", "9.99", [1] },
		{ "releasedOn", "2026-01-03", [3] },
		{ "retiredOn", "2026-06-30", [6] },
		{ "opensAt", "09:00", [1] },
		{ "categoryKey", "2", [3, 4] },
		{ "name", "Gizmo", [3] },
		{ "name", "Giz", [] }
	};

	internal static PaginateConfig<Product> Words(Action<PaginateConfigBuilder<Product>>? configure = null) {

		return PaginateConfig<Product>.Create(b => {
			b.WithLimits(50, 50)
				.WithTieBreaker(p => p.Id)
				.WithSearchMode(PaginateSearchMode.AllWords)
				.Searchable("name", p => p.Name)
				.Searchable("description", p => p.Description)
				.Searchable("category", p => p.Category!.Name)
				.SearchableValue("rank", p => p.Rank)
				.SearchableWhere("reviewer", (p, term) => p.Reviews.Any(r => PaginateFunctions.Matches(r.Reviewer, term)));
			configure?.Invoke(b);
		});

	}

	internal readonly static PaginateConfig<Product> Values = PaginateConfig<Product>.Create(b => b
		.WithLimits(50, 50)
		.WithTieBreaker(p => p.Id)
		.SearchableValue("rank", p => p.Rank)
		.SearchableValue("status", p => p.Status)
		.SearchableValue("externalId", p => p.ExternalId)
		.SearchableValue("price", p => p.Price)
		.SearchableValue("releasedOn", p => p.ReleasedOn)
		.SearchableValue("retiredOn", p => p.RetiredOn)
		.SearchableValue("opensAt", p => p.OpensAt)
		.SearchableValue("categoryKey", p => p.Category!.Id)
		.SearchableValue("name", p => p.Name)
	);

	private async Task BothLegsReturn(int[] expected, PaginateQuery request, PaginateConfig<Product> config) {

		Assertions.HasIds(await TestData.Products().AsQueryable().PageAsync<ProductDto>(request, config), expected);

		await using var context = fixture.CreateContext();
		Assertions.HasIds(await SqliteFixture.Products(context).PageAsync<ProductDto>(request, config), expected);

	}

	private static async Task<PaginateQueryException> Rejects(PaginateQuery request, PaginateConfig<Product> config) {
		return await Assert.ThrowsAsync<PaginateQueryException>(() => TestData.Products().AsQueryable().PageAsync<ProductDto>(request, config));
	}

	private string Where(PaginateQuery request, PaginateConfig<Product> config) {
		using var context = fixture.CreateContext();
		string sql = SqlText.Statement(SqliteFixture.Products(context).ApplyPaginateFilters(request, config).Query.ToQueryString());

		return sql[sql.IndexOf("WHERE", StringComparison.Ordinal)..];
	}

	private static int Count(string text, string part) { return text.Split(part).Length - 1; }

	#region Words

	[Theory]
	[MemberData(nameof(WordCases))]
	public Task Every_word_has_to_be_found_in_some_field(string term, int[] expected) { return BothLegsReturn(expected, Query.Search(term), Words()); }

	[Fact]
	public Task Without_the_mode_the_term_is_one_piece_of_text() { return BothLegsReturn([], Query.Search("wid basic"), Words(b => b.WithSearchMode(PaginateSearchMode.Phrase))); }

	[Fact]
	public Task SearchBy_narrows_every_word() { return BothLegsReturn([], Query.Search("wid basic", "name"), Words()); }

	[Fact]
	public async Task The_echo_carries_the_whole_term() {
		var page = await TestData.Products().AsQueryable().PageAsync<ProductDto>(Query.Search("  wid  basic "), Words());

		Assert.Equal("wid  basic", page.Meta.Search);
	}

	[Fact]
	public void A_word_sent_twice_is_one_condition_and_one_in_another_case_is_not() {

		var config = PaginateConfig<Product>.Create(b => b.WithLimits(50, 50).WithTieBreaker(p => p.Id).WithSearchMode(PaginateSearchMode.AllWords).Searchable("name", p => p.Name));

		// Not next to each other: EF Core folds two equal conditions side by side into one by itself.
		Assert.Equal(2, Count(Where(Query.Search("wid gad wid"), config), " LIKE "));
		Assert.Equal(2, Count(Where(Query.Search("wid WID"), config), " LIKE "));

	}

	[Fact]
	public async Task More_words_than_allowed_are_rejected_counted_as_sent() {

		Assertions.HasIds(await TestData.Products().AsQueryable().PageAsync<ProductDto>(Query.Search("w w w w w w w w"), Words()), 1, 2, 8);

		var rejection = await Rejects(Query.Search("w w w w w w w w w"), Words());
		Assert.Equal(PaginateQueryError.TooManySearchWords, rejection.Code);
		Assert.Equal("Search term must not have more than 8 words.", rejection.Message);

		Assert.Equal("Search term must not have more than 2 words.", (await Rejects(Query.Search("a b c"), Words(b => b.WithSearchMode(PaginateSearchMode.AllWords, maxWords: 2)))).Message);

		// The number says nothing about a term that is not split.
		await BothLegsReturn([], Query.Search("a b c"), Words(b => b.WithSearchMode(PaginateSearchMode.Phrase, maxWords: 2)));

	}

	[Fact]
	public async Task The_longest_word_has_to_reach_the_minimum_length() {

		var config = Words(b => b.WithMinSearchLength(3));

		await BothLegsReturn([1], Query.Search("wid a b"), config);

		var rejection = await Rejects(Query.Search("wi ba si"), config);
		Assert.Equal(PaginateQueryError.SearchTermTooShort, rejection.Code);
		Assert.Equal("Search term must have a word of at least 3 characters.", rejection.Message);

	}

	[Fact]
	public void The_mode_resolves_like_every_other_default() {

		PaginateConfigDefaults.Shared = new PaginateConfigDefaults { SearchMode = PaginateSearchMode.AllWords, MaxSearchWords = 5 };

		IPaginateConfig shared = Plain();
		Assert.Equal((PaginateSearchMode.AllWords, 5), (shared.SearchMode, shared.MaxSearchWords));

		// Naming the mode does not reset the number of words.
		IPaginateConfig own = Plain(b => b.WithSearchMode(PaginateSearchMode.Phrase));
		Assert.Equal((PaginateSearchMode.Phrase, 5), (own.SearchMode, own.MaxSearchWords));

		PaginateConfigDefaults.Shared = new PaginateConfigDefaults();

		IPaginateConfig none = Plain();
		Assert.Equal((PaginateSearchMode.Phrase, 8), (none.SearchMode, none.MaxSearchWords));

		PaginateConfigDefaults.Shared = new PaginateConfigDefaults { MaxSearchWords = 0 };
		Assert.Contains("MaxSearchWords", Assert.Throws<InvalidOperationException>(() => Plain()).Message, StringComparison.Ordinal);
		Assert.Throws<ArgumentOutOfRangeException>(() => Plain(b => b.WithSearchMode(PaginateSearchMode.AllWords, 0)));

		static PaginateConfig<Product> Plain(Action<PaginateConfigBuilder<Product>>? configure = null) {
			return PaginateConfig<Product>.Create(b => {
				b.WithLimits(50, 50).WithTieBreaker(p => p.Id);
				configure?.Invoke(b);
			});
		}

	}

	#endregion

	#region Whole values

	[Theory]
	[MemberData(nameof(ValueCases))]
	public Task A_value_field_is_found_by_its_whole_value(string field, string term, int[] expected) { return BothLegsReturn(expected, Query.Search(term, field), Values); }

	[Fact]
	public async Task A_term_no_searched_field_can_hold_finds_nothing_and_is_no_error() {
		await BothLegsReturn([], Query.Search("widget", "rank", "status"), Values);
		await BothLegsReturn([], Query.Search("10 widget", "rank"), Words());
	}

	[Fact]
	public void The_bare_column_is_compared() {
		Assert.Equal("""WHERE "p"."Rank" = @p""", Where(Query.Search("30", "rank"), Values));
	}

	[Fact]
	public void The_metadata_reports_the_type_of_the_value() {
		Assert.Equal(typeof(int), Values.SearchableFields.Single(field => field.Name == "rank").Type);
		Assert.Equal(typeof(string), Words().SearchableFields.Single(field => field.Name == "reviewer").Type);
	}

	[Fact]
	public void A_type_nothing_reads_a_value_into_is_a_configuration_error() {

		string message = Assert.Throws<InvalidOperationException>(() => PaginateConfig<Product>.Create(b => b.SearchableValue("category", p => p.Category))).Message;
		Assert.Contains("nothing reads 'Category' of field 'category'", message, StringComparison.Ordinal);

		Assert.Throws<InvalidOperationException>(() => PaginateConfig<Product>.Create(b => b.SearchableValue("tags", p => p.Tags)));

	}

	/// <summary>The documented way to find a part of a number, which needs no API of its own.</summary>
	[Fact]
	public Task A_part_of_a_number_is_found_through_its_text() {

		var config = PaginateConfig<Product>.Create(b => b.WithLimits(50, 50).WithTieBreaker(p => p.Id).Searchable("rank", p => p.Rank.ToString()));

		return BothLegsReturn([3], Query.Search("3"), config);

	}

	#endregion

	#region Conditions

	/// <summary>A condition over <c>Matches</c> is the search itself, so both have to find the same rows whatever the term holds.</summary>
	[Theory]
	[InlineData("wid")]
	[InlineData("APPLE")]
	[InlineData("a_b")]
	[InlineData("a%c")]
	[InlineData("%")]
	[InlineData("[a]")]
	[InlineData("old")]
	public async Task Matches_compares_the_way_the_search_does(string term) {

		var fields = PaginateConfig<Product>.Create(b => b.WithLimits(50, 50).WithTieBreaker(p => p.Id).Searchable("name", p => p.Name).Searchable("description", p => p.Description).Searchable("category", p => p.Category!.Name));
		var condition = PaginateConfig<Product>.Create(b => b
			.WithLimits(50, 50)
			.WithTieBreaker(p => p.Id)
			.SearchableWhere("text", (p, value) => PaginateFunctions.Matches(p.Name, value) || PaginateFunctions.Matches(p.Description, value) || PaginateFunctions.Matches(p.Category!.Name, value))
		);

		var expected = await TestData.Products().AsQueryable().PageAsync<ProductDto>(Query.Search(term), fields);

		await BothLegsReturn([.. expected.Items.Select(item => item.Id)], Query.Search(term), condition);

	}

	[Fact]
	public void A_condition_gets_its_term_as_a_parameter() {

		var config = PaginateConfig<Product>.Create(b => b.WithLimits(50, 50).WithTieBreaker(p => p.Id).SearchableWhere("name", (p, term) => p.Name == term));

		Assert.Equal("""WHERE "p"."Name" = @p""", Where(Query.Search("Gizmo"), config));

	}

	[Fact]
	public void Matches_takes_only_the_condition_s_own_value() {

		string message = Assert.Throws<InvalidOperationException>(() => PaginateConfig<Product>.Create(b => b.SearchableWhere("name", (p, term) => PaginateFunctions.Matches(p.Name, term.Trim())))).Message;

		Assert.Contains("in field 'name' takes the condition's own value parameter 'term'", message, StringComparison.Ordinal);
		Assert.Throws<InvalidOperationException>(() => PaginateFunctions.Matches("a", "a"));

	}

	#endregion

}
