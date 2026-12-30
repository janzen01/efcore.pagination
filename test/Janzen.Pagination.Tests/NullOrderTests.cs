using Janzen.Pagination.EntityFrameworkCore.Engine;

using Microsoft.EntityFrameworkCore;

using System.Linq.Expressions;

namespace Janzen.Pagination.Tests;

/// <summary>
///     Where a sort puts the rows without a value. The first theory runs over memory and SQLite, which put them on the same side
///     by themselves; <see cref="PostgreSqlLegTests" /> runs the same cases on PostgreSQL, which puts them on the other.
/// </summary>
[Collection("ConfigDefaults")]
public sealed class NullOrderTests(SqliteFixture fixture) : IClassFixture<SqliteFixture>, IDisposable {

	private readonly PaginateConfigDefaults _previous = PaginateConfigDefaults.Shared;

	public void Dispose() { PaginateConfigDefaults.Shared = _previous; }

	/// <summary>
	///     Rows 2 and 5 have no description, row 5 has no category, only rows 1 and 2 have a review, and only row 6 is retired.
	///     Field, direction, null order, ids.
	/// </summary>
	public static TheoryData<string, string, PaginateNullOrder, int[]> Orders => new() {
		{ "retiredOn", "ASC", PaginateNullOrder.First, [1, 2, 3, 4, 5, 7, 8, 6] },
		{ "retiredOn", "ASC", PaginateNullOrder.Last, [6, 1, 2, 3, 4, 5, 7, 8] },
		{ "retiredOn", "DESC", PaginateNullOrder.First, [1, 2, 3, 4, 5, 7, 8, 6] },
		{ "retiredOn", "DESC", PaginateNullOrder.Last, [6, 1, 2, 3, 4, 5, 7, 8] },
		{ "description", "ASC", PaginateNullOrder.First, [2, 5, 1, 4, 8, 6, 3, 7] },
		{ "description", "ASC", PaginateNullOrder.Last, [1, 4, 8, 6, 3, 7, 2, 5] },
		{ "description", "DESC", PaginateNullOrder.First, [2, 5, 7, 3, 6, 8, 4, 1] },
		{ "description", "DESC", PaginateNullOrder.Last, [7, 3, 6, 8, 4, 1, 2, 5] },
		{ "category", "ASC", PaginateNullOrder.Last, [1, 2, 6, 7, 8, 3, 4, 5] },
		{ "category", "DESC", PaginateNullOrder.First, [5, 3, 4, 7, 8, 1, 2, 6] },
		{ "categoryKey", "ASC", PaginateNullOrder.Last, [1, 2, 6, 3, 4, 7, 8, 5] },
		{ "categoryKey", "DESC", PaginateNullOrder.First, [5, 7, 8, 3, 4, 1, 2, 6] },
		{ "bestRating", "ASC", PaginateNullOrder.Last, [2, 1, 3, 4, 5, 6, 7, 8] },
		{ "bestRating", "DESC", PaginateNullOrder.First, [3, 4, 5, 6, 7, 8, 1, 2] }
	};

	internal static PaginateConfig<Product> Config(Action<PaginateConfigBuilder<Product>>? configure = null) {

		return PaginateConfig<Product>.Create(b => {
			b.WithLimits(50, 50)
				.WithTieBreaker(p => p.Id)
				.Sortable("rank", p => p.Rank)
				.Sortable("retiredOn", p => p.RetiredOn)
				.Sortable("description", p => p.Description)
				.Sortable("category", p => p.Category!.Name)
				.Sortable("categoryKey", p => p.Category!.Id)
				.Sortable("bestRating", p => p.Reviews.Max(r => (int?)r.Rating));
			configure?.Invoke(b);
		});

	}

	private static PaginateNullOrder OrderOf(IPaginateConfig config, string field) { return Assert.Single(config.SortableFields, item => item.Name == field).NullOrder; }

	private async Task SqliteReturns(int[] expected, PaginateQuery request, PaginateConfig<Product> config) {
		await using var context = fixture.CreateContext();
		var page = await SqliteFixture.Products(context).PageAsync<ProductDto>(request, config);

		Assert.Equal(expected, page.Items.Select(item => item.Id));
	}

	private string OrderBy(PaginateQuery request, PaginateConfig<Product> config) {
		using var context = fixture.CreateContext();
		string sql = SqliteFixture.Products(context).ApplyPagination(request, config).Query.ToQueryString();

		return sql[sql.LastIndexOf("ORDER BY", StringComparison.Ordinal)..].Split('\n')[0].TrimEnd('\r');
	}

	[Theory]
	[MemberData(nameof(Orders))]
	public async Task Nulls_go_where_the_configuration_puts_them(string field, string direction, PaginateNullOrder order, int[] expected) {

		var request = Query.Sort($"{field}:{direction}");
		var config = Config(b => b.WithDefaultNullOrder(order));

		Assert.Equal(expected, (await TestData.Products().AsQueryable().PageAsync<ProductDto>(request, config)).Items.Select(item => item.Id));
		await SqliteReturns(expected, request, config);

	}

	/// <summary>SQLite sorts nulls first ascending and last descending, so the extra key would only cost it the index.</summary>
	[Theory]
	[InlineData("ASC", PaginateNullOrder.First, "ORDER BY \"p\".\"RetiredOn\", \"p\".\"Id\"")]
	[InlineData("DESC", PaginateNullOrder.Last, "ORDER BY \"p\".\"RetiredOn\" DESC, \"p\".\"Id\"")]
	[InlineData("ASC", PaginateNullOrder.Last, "ORDER BY \"p\".\"RetiredOn\" IS NULL, \"p\".\"RetiredOn\", \"p\".\"Id\"")]
	[InlineData("DESC", PaginateNullOrder.First, "ORDER BY \"p\".\"RetiredOn\" IS NULL DESC, \"p\".\"RetiredOn\" DESC, \"p\".\"Id\"")]
	[InlineData("ASC", PaginateNullOrder.ProviderDefault, "ORDER BY \"p\".\"RetiredOn\", \"p\".\"Id\"")]
	public void The_query_changes_only_where_the_database_would_not_do_it(string direction, PaginateNullOrder order, string expected) {
		Assert.Equal(expected, OrderBy(Query.Sort($"retiredOn:{direction}"), Config(b => b.WithDefaultNullOrder(order))));
	}

	/// <summary>PostgreSQL is the mirror image. The SQL is only generated here, nothing opens a connection.</summary>
	[Theory]
	[InlineData("ASC", PaginateNullOrder.Last, "ORDER BY p.\"RetiredOn\", p.\"Id\"")]
	[InlineData("DESC", PaginateNullOrder.First, "ORDER BY p.\"RetiredOn\" DESC, p.\"Id\"")]
	[InlineData("ASC", PaginateNullOrder.First, "ORDER BY p.\"RetiredOn\" IS NULL DESC, p.\"RetiredOn\", p.\"Id\"")]
	[InlineData("DESC", PaginateNullOrder.Last, "ORDER BY p.\"RetiredOn\" IS NULL, p.\"RetiredOn\" DESC, p.\"Id\"")]
	public void PostgreSql_gets_the_key_in_the_other_half_of_the_cases(string direction, PaginateNullOrder order, string expected) {
		using var context = new TestDbContext(new DbContextOptionsBuilder<TestDbContext>().UseNpgsql("Host=never-opened").Options);
		string sql = context.Products.ApplyPagination(Query.Sort($"retiredOn:{direction}"), Config(b => b.WithDefaultNullOrder(order))).Query.ToQueryString();

		Assert.Contains($"\n{expected}\n", sql.ReplaceLineEndings("\n"), StringComparison.Ordinal);
	}

	/// <summary>No row leads to an entity, so nothing says which provider runs the query.</summary>
	[Fact]
	public void A_query_whose_provider_cannot_be_told_gets_the_key() {

		using var context = fixture.CreateContext();
		var config = PaginateConfig<string>.Create(b => b.WithLimits(50, 50).WithTieBreaker(value => value).Sortable("value", value => value).NullsFirst());
		string sql = context.Database.SqlQuery<string>($"SELECT 'a' AS Value").ApplyPagination(Query.Sort("value:ASC"), config).Query.ToQueryString();

		Assert.Contains("IS NULL DESC", sql, StringComparison.Ordinal);

	}

	[Fact]
	public void A_field_with_its_own_order_keeps_it_and_the_others_take_the_default() {

		var config = PaginateConfig<Product>.Create(b => b
			.WithLimits(5, 5)
			.WithTieBreaker(p => p.Id)
			.WithDefaultNullOrder(PaginateNullOrder.Last)
			.Sortable("retiredOn", p => p.RetiredOn).NullsFirst()
			.Sortable("description", p => p.Description)
			.Sortable("name", p => p.Name)
		);

		Assert.Equal(PaginateNullOrder.First, OrderOf(config, "retiredOn"));
		Assert.Equal(PaginateNullOrder.Last, OrderOf(config, "description"));
		Assert.Equal(PaginateNullOrder.ProviderDefault, OrderOf(config, "name"));

	}

	[Fact]
	public void The_default_comes_from_the_builder_then_the_object_then_the_shared_one() {

		PaginateConfigDefaults.Shared = new PaginateConfigDefaults { NullOrder = PaginateNullOrder.Last };
		var defaults = new PaginateConfigDefaults { NullOrder = PaginateNullOrder.First };

		PaginateConfig<Product> Build(PaginateConfigDefaults? own, Action<PaginateConfigBuilder<Product>>? configure = null) {
			return PaginateConfig<Product>.Create(own ?? new PaginateConfigDefaults(), b => {
				b.WithLimits(5, 5).WithTieBreaker(p => p.Id).Sortable("retiredOn", p => p.RetiredOn);
				configure?.Invoke(b);
			});
		}

		Assert.Equal(PaginateNullOrder.Last, OrderOf(Build(null), "retiredOn"));
		Assert.Equal(PaginateNullOrder.First, OrderOf(Build(defaults), "retiredOn"));
		Assert.Equal(PaginateNullOrder.ProviderDefault, OrderOf(Build(defaults, b => b.WithDefaultNullOrder(PaginateNullOrder.ProviderDefault)), "retiredOn"));

	}

	private sealed class Parent {
		public int Priority { get; set; }
		public string Label { get; set; } = "";
	}

	private class Row {
		public int Id { get; set; }
		public string Name { get; set; } = "";
		public string? Note { get; set; }
		public Parent Required { get; set; } = new();
		public Parent? Optional { get; set; }
		public DateTime? At { get; set; }
		public ProductStatus Status { get; set; }
		public List<Parent> Children { get; set; } = [];
	}

	private sealed class SpecialRow : Row {
		public int Extra { get; set; }
	}

	/// <summary>A key on a value that cannot be null costs an index and changes nothing, so a default leaves it alone.</summary>
	[Fact]
	public void A_default_reaches_only_what_can_be_null() {

		(Expression<Func<Row, object?>> Selector, bool CanBeNull)[] cases = [
			(row => row.Name, false),
			(row => row.Note, true),
			(row => row.Id, false),
			(row => (int)row.Status, false),
			(row => row.At, true),
			(row => row.At!.Value.Year, true),
			(row => row.Required.Priority, false),
			(row => row.Required.Label, false),
			(row => row.Optional!.Priority, true),
			(row => row.Optional!.Label, true),
			(row => ((SpecialRow)row).Extra, true),
			(row => row.Children.Count, false),
			(row => row.Children.Max(child => (int?)child.Priority), true)
		];

		Assert.All(cases, item => Assert.Equal(item.CanBeNull, new PaginateSortField("x", item.Selector, typeof(object)).CanBeNull()));

	}

	/// <summary>An <c>int</c> that is null in SQL for a row without a parent: the type cannot tell, so the call is taken at its word.</summary>
	[Fact]
	public async Task An_explicit_order_is_never_second_guessed() {

		var config = PaginateConfig<Product>.Create(b => b
			.WithLimits(50, 50)
			.WithTieBreaker(p => p.Id)
			.Sortable("rank", p => p.Rank).NullsLast()
			.Sortable("categoryKey", p => p.Category!.Id).NullsLast()
		);

		Assert.Equal(PaginateNullOrder.Last, OrderOf(config, "rank"));
		await SqliteReturns([1, 2, 3, 4, 5, 6, 7, 8], Query.Sort("rank:ASC"), config);
		await SqliteReturns([1, 2, 6, 3, 4, 7, 8, 5], Query.Sort("categoryKey:ASC"), config);

	}

	[Fact]
	public async Task A_default_sort_follows_the_field_and_every_key_keeps_its_own_order() {

		var config = PaginateConfig<Product>.Create(b => b
			.WithLimits(50, 50)
			.WithTieBreaker(p => p.Id)
			.Sortable("description", p => p.Description).NullsFirst()
			.Sortable("category", p => p.Category!.Name).ShowBadge("Shop").NullsLast()
			.DefaultSortBy("category")
			.DefaultSortBy("description", PaginateSortDirection.Desc)
		);

		var page = await TestData.Products().AsQueryable().PageAsync<ProductDto>(new PaginateQuery(), config);

		Assert.Equal([2, 6, 1, 7, 8, 3, 4, 5], page.Items.Select(item => item.Id));
		await SqliteReturns([2, 6, 1, 7, 8, 3, 4, 5], new PaginateQuery(), config);
		// The extra keys are the engine's, so neither the echo nor the guard counts them.
		Assert.Equal(["category:ASC", "description:DESC"], page.Meta.SortBy);

	}

	[Fact]
	public void The_call_has_to_follow_the_field_it_is_for() {

		static void Refused(string method, Action<PaginateConfigBuilder<Product>> configure) {
			var exception = Assert.Throws<InvalidOperationException>(() => Config(configure));
			Assert.Equal($"{method} must be called immediately after the Sortable field it is for.", exception.Message);
		}

		Refused("NullsLast", b => b.Searchable("name", p => p.Name).NullsLast());
		Refused("NullsFirst", b => b.Filterable("retired", p => p.RetiredOn).NullsFirst());
		// Reads as "of the default sort", and would land on the field declared last instead.
		Refused("NullsLast", b => b.DefaultSortBy("retiredOn", PaginateSortDirection.Desc).NullsLast());
		Assert.Throws<InvalidOperationException>(() => PaginateConfig<Product>.Create(b => b.NullsLast()));

	}

}
