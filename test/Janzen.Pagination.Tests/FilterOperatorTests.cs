using Janzen.Pagination.EntityFrameworkCore.Engine;
using Janzen.Pagination.EntityFrameworkCore.Like;

using System.Linq.Expressions;

namespace Janzen.Pagination.Tests;

/// <summary>What each of the eleven operators actually matches, against real SQL.</summary>
public sealed class FilterOperatorTests(SqliteFixture fixture) : IClassFixture<SqliteFixture> {

	/// <summary>
	///     The engine's own type guards, now that <c>Build()</c> refuses the configuration that used to reach
	///     them: a filter field is constructed directly, which is the only way left to exercise the backstop.
	/// </summary>
	private static string RejectsAtRuntime(PaginateFilterOperator filterOperator) {

		var field = new PaginateScalarFilterField<Product, int>("rank", p => p.Rank, typeof(int), new HashSet<PaginateFilterOperator> { filterOperator });
		var criterion = new PaginateFilterCriterion(filterOperator, "1", false, PaginateFilterConnector.And);

		return Assert.Throws<PaginateQueryException>(() => field.BuildExpression(
			Expression.Parameter(typeof(Product), "p"),
			criterion,
			new PaginateExpressionContext(true, false, PaginateLikeDefaults.Strategy, 1, 256),
			20
		)).Message;

	}

	private async Task<PaginatedResponse<ProductDto>> Page(PaginateQuery request, PaginateConfig<Product>? config = null) {
		await using var context = fixture.CreateContext();
		return await SqliteFixture.Products(context).PageAsync<ProductDto>(request, config);
	}

	private async Task<string> Rejects(PaginateQuery request, PaginateConfig<Product>? config = null) {
		await using var context = fixture.CreateContext();
		return await Assertions.RejectsAsync(() => SqliteFixture.Products(context).PageAsync<ProductDto>(request, config));
	}

	// --- $eq -------------------------------------------------------------------------------------------

	[Fact]
	public async Task Eq_matches_an_int() { Assertions.HasIds(await Page(Query.Filter("id", "$eq:3")), 3); }

	[Fact]
	public async Task Eq_matches_a_string() { Assertions.HasIds(await Page(Query.Filter("name", "$eq:Gizmo")), 3); }

	[Fact]
	public async Task Eq_matches_an_enum_by_name() { Assertions.HasIds(await Page(Query.Filter("status", "$eq:Draft")), 3, 5); }

	[Fact]
	public async Task Eq_matches_a_bool() { Assertions.HasIds(await Page(Query.Filter("isFeatured", "$eq:true")), 1, 7); }

	[Fact]
	public async Task Eq_matches_a_guid() {
		Assertions.HasIds(await Page(Query.Filter("externalId", $"$eq:{TestData.ExternalId(4)}")), 4);
	}

	[Fact]
	public async Task Eq_matches_a_decimal() { Assertions.HasIds(await Page(Query.Filter("price", "$eq:9.99")), 1); }

	[Fact]
	public async Task Eq_reaches_through_a_navigation() {
		Assertions.HasIds(await Page(Query.Filter("categoryName", "$eq:Food")), 7, 8);
	}

	// --- $in -------------------------------------------------------------------------------------------

	[Fact]
	public async Task In_matches_any_listed_value() { Assertions.HasIds(await Page(Query.Filter("id", "$in:2,4,6")), 2, 4, 6); }

	[Fact]
	public async Task In_trims_the_listed_values() { Assertions.HasIds(await Page(Query.Filter("id", "$in: 2 , 4 ")), 2, 4); }

	[Fact]
	public async Task In_needs_at_least_one_value() {
		Assert.Equal("Filter 'id' requires at least one '$in' value.", await Rejects(Query.Filter("id", "$in:")));
	}

	// --- $null -----------------------------------------------------------------------------------------

	[Fact]
	public async Task Null_matches_the_unset_rows() {
		Assertions.HasIds(await Page(Query.Filter("discontinuedAt", "$null")), 1, 2, 3, 4, 5, 7, 8);
	}

	[Fact]
	public async Task Not_null_matches_the_set_rows() {
		Assertions.HasIds(await Page(Query.Filter("discontinuedAt", "$not:$null")), 6);
	}

	[Fact]
	public async Task Null_on_a_non_nullable_value_type_matches_nothing() {
		Assert.Empty((await Page(Query.Filter("rank", "$null"))).Items);
	}

	[Fact]
	public async Task Not_null_on_a_non_nullable_value_type_matches_everything() {
		Assert.Equal(8, (await Page(Query.Filter("rank", "$not:$null"))).Meta.TotalItems);
	}

	[Theory]
	[InlineData("$not:$eq:a basic widget")]
	[InlineData("$not:$ilike:widget")]
	public async Task A_negated_comparison_matches_the_rows_with_no_value(string criterion) {

		// Products 2 and 5 have no description. A bare SQL NOT would leave them out, because NOT NULL is not true.
		var request = Query.Filter("description", criterion);

		Assertions.HasIds(await Page(request), 2, 3, 4, 5, 6, 7, 8);
		Assertions.HasIds(await TestData.Products().AsQueryable().PageAsync<ProductDto>(request), 2, 3, 4, 5, 6, 7, 8);

	}

	// --- string patterns -------------------------------------------------------------------------------

	[Fact]
	public async Task StartsWith_anchors_at_the_beginning() { Assertions.HasIds(await Page(Query.Filter("name", "$sw:Wid")), 1, 2); }

	[Fact]
	public async Task Ilike_matches_a_substring() { Assertions.HasIds(await Page(Query.Filter("name", "$ilike:idget")), 1); }

	[Fact]
	public async Task Percent_in_the_value_is_escaped() {
		// Unescaped this would be "a<anything>c" and match "a_b_c"; escaped it is the literal text "a%c".
		Assert.Empty((await Page(Query.Filter("name", "$ilike:a%c"))).Items);
	}

	[Fact]
	public async Task Underscore_in_the_value_is_escaped() {
		// Unescaped "50_ off" would match "50% off bundle"; escaped it is a literal underscore.
		Assert.Empty((await Page(Query.Filter("name", "$ilike:50_ off"))).Items);
		Assertions.HasIds(await Page(Query.Filter("name", "$ilike:50% off")), 4);
	}

	[Fact]
	public async Task Bracket_in_the_value_is_escaped() {

		// SQL Server reads a bare "[a]" as a one-character range. PostgreSQL and SQLite read any escaped character as
		// a literal, so escaping it unconditionally keeps a single pattern correct on all three. Asserted on the
		// pattern because SQLite cannot tell the two forms apart; the query only proves it accepts the escaped one.
		Assert.Equal("\\[a]", PaginateExpressionUtils.EscapeLikePattern("[a]"));

		Assert.Empty((await Page(Query.Filter("name", "$ilike:[a]"))).Items);

	}

	[Fact]
	public async Task Contains_on_a_string_is_the_same_as_ilike() {
		var contains = await Page(Query.Filter("name", "$contains:idget"));
		var ilike = await Page(Query.Filter("name", "$ilike:idget"));

		Assert.Equal(ilike.Items.Select(i => i.Id), contains.Items.Select(i => i.Id));
	}

	[Fact]
	public void Pattern_operators_reject_a_non_string_field() {
		Assert.Equal("Filter 'rank' supports string pattern operators only for string fields.", RejectsAtRuntime(PaginateFilterOperator.StartsWith));
	}

	// --- $contains over collections ---------------------------------------------------------------------

	[Fact]
	public async Task Contains_on_a_collection_requires_every_value() {
		Assertions.HasIds(await Page(Query.Filter("tags", "$contains:red,small")), 1);
	}

	[Fact]
	public async Task Contains_on_a_collection_matches_a_single_value() {
		Assertions.HasIds(await Page(Query.Filter("tags", "$contains:green")), 7, 8);
	}

	/// <summary>Counts what a predicate asks for and how deep it nests, without running it.</summary>
	private sealed class PredicateShape : ExpressionVisitor {

		private int _level;

		public int Depth { get; private set; }

		public int ContainsCalls { get; private set; }

		public List<string> Values { get; } = [];

		public override Expression? Visit(Expression? node) {
			Depth = Math.Max(Depth, ++_level);
			var visited = base.Visit(node);
			_level--;
			return visited;
		}

		protected override Expression VisitMethodCall(MethodCallExpression node) {
			if (node.Method.Name == nameof(Enumerable.Contains)) ContainsCalls++;
			return base.VisitMethodCall(node);
		}

		protected override Expression VisitConstant(ConstantExpression node) {
			if (node.Value is string value) Values.Add(value);
			return node;
		}

	}

	/// <summary>
	///     A chain of AND-ed conditions is as deep as the list is long, and walking it overflows the stack for a list
	///     that is long enough. The conditions of one list are therefore joined as a balanced tree.
	/// </summary>
	[Theory]
	[InlineData(true, false, false)]  // a relational database
	[InlineData(false, true, false)]  // a list
	[InlineData(true, false, true)]   // an EF Core provider that is not relational
	[InlineData(false, false, false)] // a LINQ provider that is neither EF Core nor a list
	public void Contains_on_a_collection_asks_for_each_value_in_a_shallow_tree(bool useDatabaseFunctions, bool inMemory, bool nonRelational) {

		var field = new PaginateScalarFilterField<Product, List<string>>("tags", p => p.Tags, typeof(List<string>), new HashSet<PaginateFilterOperator> { PaginateFilterOperator.Contains });
		string[] values = [.. Enumerable.Range(1, 1_024).Select(number => $"tag{number}")];
		var shape = new PredicateShape();

		shape.Visit(field.BuildExpression(
			Expression.Parameter(typeof(Product), "p"),
			new PaginateFilterCriterion(PaginateFilterOperator.Contains, string.Join(',', values), false, PaginateFilterConnector.And),
			new PaginateExpressionContext(useDatabaseFunctions, inMemory, PaginateLikeDefaults.Strategy, 1, 256, nonRelational),
			values.Length
		));

		Assert.Equal(values.Length, shape.ContainsCalls);
		Assert.Equal(values, shape.Values);
		Assert.InRange(shape.Depth, 1, 29);

	}

	[Fact]
	public async Task Contains_needs_at_least_one_value() {
		Assert.Equal("Filter 'tags' requires at least one '$contains' value.", await Rejects(Query.Filter("tags", "$contains:")));
	}

	[Fact]
	public void Contains_rejects_a_scalar_field() {
		Assert.Equal("Filter 'rank' supports '$contains' only for string or collection fields.", RejectsAtRuntime(PaginateFilterOperator.Contains));
	}

	// --- comparisons ------------------------------------------------------------------------------------

	[Theory]
	[InlineData("$lt:30", new[] { 1, 2 })]
	[InlineData("$lte:30", new[] { 1, 2, 3 })]
	[InlineData("$gt:60", new[] { 7, 8 })]
	[InlineData("$gte:60", new[] { 6, 7, 8 })]
	public async Task Comparison_operators_bound_the_range(string criterion, int[] expected) {
		Assertions.HasIds(await Page(Query.Filter("rank", criterion)), expected);
	}

	[Fact]
	public async Task Between_is_inclusive() { Assertions.HasIds(await Page(Query.Filter("rank", "$btw:20,40")), 2, 3, 4); }

	[Theory]
	[InlineData("$btw:20")]
	[InlineData("$btw:20,30,40")]
	public async Task Between_needs_exactly_two_values(string criterion) {
		Assert.Equal("Filter 'rank' requires exactly two '$btw' values.", await Rejects(Query.Filter("rank", criterion)));
	}

	// --- FilterableMany ---------------------------------------------------------------------------------

	[Fact]
	public async Task Collection_filter_matches_any_element() { Assertions.HasIds(await Page(Query.Filter("reviewer", "$eq:ann")), 1, 2); }

	[Fact]
	public async Task Collection_filter_in_matches_any_element_and_any_value() {
		Assertions.HasIds(await Page(Query.Filter("reviewer", "$in:bob,cid")), 1);
	}

	[Fact]
	public async Task Repeating_a_collection_filter_ands_the_existence_checks() {
		// "has a review by ann" AND "has a review by bob" -- two EXISTS clauses, not one element matching both.
		Assertions.HasIds(await Page(Query.Filter("reviewer", "$eq:ann", "$eq:bob")), 1);
	}

	[Theory]
	[InlineData("$not:$eq:ann", new[] { 1 })]
	[InlineData("$not:$in:ann,bob", new[] { 1 })]
	[InlineData("$not:$eq:nobody", new[] { 1, 2 })]
	public async Task Negating_a_collection_filter_negates_it_for_the_element(string criterion, int[] expected) {

		// "Has a review by someone else", not "has no review by ann": product 1 is reviewed by ann and matches, and
		// products 3 to 8 have no review at all, so nothing about them can.
		var request = Query.Filter("reviewer", criterion);

		Assertions.HasIds(await Page(request), expected);
		Assertions.HasIds(await TestData.Products().AsQueryable().PageAsync<ProductDto>(request), expected);

	}

	[Fact]
	public async Task Collection_filter_works_on_a_non_string_element_value() {
		Assertions.HasIds(await Page(Query.Filter("rating", "$gte:4")), 1);
	}

}
