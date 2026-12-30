using Microsoft.EntityFrameworkCore;

using System.ComponentModel.DataAnnotations.Schema;

using static Janzen.Pagination.EntityFrameworkCore.Configuration.PaginateConfigProblemKind;

namespace Janzen.Pagination.Tests;

/// <summary>
///     <c>FindProblems</c> over a model with one mistake of every kind. Nothing here connects to a database: the SQLite file
///     does not exist and the PostgreSQL host cannot be resolved.
/// </summary>
public sealed class ConfigProblemTests : IDisposable {

	private readonly CheckedContext _sqlite = new(new DbContextOptionsBuilder<CheckedContext>().UseSqlite("Data Source=/nowhere/none.db;Mode=ReadOnly").Options);
	private readonly CheckedContext _postgreSql = new(new DbContextOptionsBuilder<CheckedContext>().UseNpgsql("Host=nowhere.invalid;Database=none").Options);

	public void Dispose() {
		_sqlite.Dispose();
		_postgreSql.Dispose();
	}

	[Fact]
	public void A_sound_configuration_has_no_problem() {

		var config = Config(b => b
			.WithGuards(maxFilterValues: 2)
			.WithMinSearchLength(3)
			.WithDefaultNullOrder(PaginateNullOrder.Last)
			.Sortable("name", x => x.Name)
			.Sortable("alias", x => x.Alias)
			.DefaultSortBy("name")
			.Searchable("name", x => x.Name)
			.SearchableValue("id", x => x.Id)
			.SearchableValue("level", x => x.Level)
			.SearchableWhere("notes", (x, term) => x.Children.Any(child => PaginateFunctions.Matches(child.Note, term)))
			.Filterable("name", x => x.Name)
			.Filterable("id", x => x.Id)
			.Filterable("level", x => x.Level, PaginateFilterOperator.Eq, PaginateFilterOperator.In, PaginateFilterOperator.GreaterThan)
			.Filterable("textLevel", x => x.TextLevel)
			.Filterable("key", x => x.Key)
			.Filterable("active", x => x.Active)
			.Filterable("at", x => x.At).WholeDays()
			.Filterable("day", x => x.Day)
			.Filterable("opens", x => x.Opens)
			.Filterable("takes", x => x.Takes, PaginateFilterOperator.Eq)
			.Filterable("letter", x => x.Letter)
			.Filterable("ratio", x => x.Ratio)
			.Filterable("tags", x => x.Tags, PaginateFilterOperator.Contains)
			.Filterable("levels", x => x.Levels, PaginateFilterOperator.Contains)
			.FilterableMany("note", x => x.Children, child => child.Note)
			.FilterableWhere<int>("above", (x, value) => x.Id > value)
		);

		Assert.Empty(config.FindProblems(_sqlite.Items));
		Assert.Empty(config.FindProblems(_postgreSql.Items));

	}

	[Fact]
	public void Every_declaration_is_translated_and_the_one_that_fails_is_named() {

		var config = Config(b => b
			.Sortable("shout", x => Shout(x.Name))
			.Searchable("shout", x => Shout(x.Name))
			.SearchableValue("masked", x => Mask(x.Key))
			.SearchableWhere("whisper", (x, term) => Shout(x.Name) == term)
			.Filterable("shout", x => Shout(x.Name), PaginateFilterOperator.Eq)
			.FilterableMany("note", x => x.Children, child => Shout(child.Note), PaginateFilterOperator.Eq)
			.FilterableWhere<string>("whisper", (x, value) => Shout(x.Name) == value)
			.Sortable("computed", x => x.Computed)
			.Sortable("name", x => x.Name)
		);

		var problems = config.FindProblems(_postgreSql.Items);

		Assert.All(problems, problem => Assert.Equal(NotTranslatable, problem.Kind));
		Assert.Equal(
			["Sort 'computed'", "Sort 'shout'", "Search 'masked'", "Search 'shout'", "Search 'whisper'", "Filter 'note' with $eq", "Filter 'shout' with $eq", "Filter 'whisper' with $eq"],
			problems.Select(problem => problem.Message[..problem.Message.IndexOf(':')])
		);
		Assert.Equal(["computed", "shout", "masked", "shout", "whisper", "note", "shout", "whisper"], problems.Select(problem => problem.Field));
		Assert.Contains("Shout", problems[1].Message, StringComparison.Ordinal);

	}

	[Fact]
	public void What_one_provider_cannot_do_is_a_problem_there_only_and_one_for_all_its_operators() {

		var config = Config(b => b.Sortable("seen", x => x.Seen).Filterable("seen", x => x.Seen));

		Assert.Empty(config.FindProblems(_postgreSql.Items));

		var problems = config.FindProblems(_sqlite.Items);
		Assert.Equal([("seen", NotTranslatable), ("seen", NotTranslatable)], problems.Select(problem => (problem.Field, problem.Kind)));
		Assert.StartsWith("Filter 'seen' with $lt, $lte, $gt, $gte, $btw: ", problems[1].Message, StringComparison.Ordinal);

	}

	/// <summary>A moment is compared for equality there and a day is a range, so the field works until somebody sends a date.</summary>
	[Fact]
	public void A_whole_day_is_checked_beside_the_moment() {

		Assert.Empty(Config(b => b.Filterable("seen", x => x.Seen, PaginateFilterOperator.Eq)).FindProblems(_sqlite.Items));

		var problem = Assert.Single(Config(b => b.Filterable("seen", x => x.Seen, PaginateFilterOperator.Eq).WholeDays()).FindProblems(_sqlite.Items));
		Assert.Equal(("seen", NotTranslatable), (problem.Field, problem.Kind));

	}

	[Fact]
	public void A_field_switched_off_is_checked_too() {

		var config = Config(b => b
			.Sortable("sort", x => Shout(x.Name)).ShowBadge("admin").When(false)
			.Searchable("search", x => Shout(x.Name)).ShowBadge("admin").When(false)
			.Filterable("filter", x => Shout(x.Name), PaginateFilterOperator.Eq).ShowBadge("admin").When(false)
		);

		Assert.Equal(["sort", "search", "filter"], config.FindProblems(_postgreSql.Items).Select(problem => problem.Field));

	}

	[Fact]
	public void A_filter_that_refuses_every_value_is_a_problem() {

		var config = Config(b => b
			.WithGuards(maxFilterValues: 1)
			.Filterable("site", x => x.Site, PaginateFilterOperator.Eq, PaginateFilterOperator.In, PaginateFilterOperator.Null)
			.Filterable("tags", x => x.Tags, PaginateFilterOperator.Contains, PaginateFilterOperator.Eq)
			.Filterable("id", x => x.Id)
		);

		var problems = config.FindProblems(_postgreSql.Items);

		Assert.All(problems, problem => Assert.Equal(AlwaysRejected, problem.Kind));
		Assert.Equal(["Filter 'id' with $btw", "Filter 'site' with $eq, $in", "Filter 'tags' with $eq"], problems.Select(problem => problem.Message[..problem.Message.IndexOf(':')]));

	}

	[Fact]
	public void A_type_no_sample_fits_is_reported_as_not_checked() {

		PaginateTypeSupport.RegisterValueParser(typeof(Sku), text => text.StartsWith("SKU-", StringComparison.Ordinal) ? new Sku(text) : throw new FormatException());

		var problem = Assert.Single(Config(b => b.Filterable("sku", x => x.Sku, PaginateFilterOperator.Eq)).FindProblems(_postgreSql.Items));

		Assert.Equal(("sku", NotChecked), (problem.Field, problem.Kind));
		Assert.Contains("'Sku'", problem.Message, StringComparison.Ordinal);

	}

	[Fact]
	public void A_tie_breaker_has_to_be_a_key_or_a_unique_column_that_is_never_null() {

		Assert.Null(TieBreakerProblem(_sqlite.Items, b => b.WithTieBreaker(x => x.Id)));
		Assert.Null(TieBreakerProblem(_sqlite.Items, b => b.WithTieBreaker(x => x.Code)));
		Assert.Null(TieBreakerProblem(_sqlite.Items, b => b.WithTieBreaker(x => x.Key)));
		Assert.Equal(TieBreakerNotUnique, TieBreakerProblem(_sqlite.Items, b => b.WithTieBreaker(x => x.Name)));
		Assert.Equal(TieBreakerNotUnique, TieBreakerProblem(_sqlite.Items, b => b.WithTieBreaker(x => x.Alias)));
		Assert.Equal(TieBreakerNotUnique, TieBreakerProblem(_sqlite.Items, b => b.WithTieBreaker(x => x.Region)));
		Assert.Equal(TieBreakerNotUnique, TieBreakerProblem(_sqlite.Children, b => b.WithTieBreaker(x => x.Line)));
		Assert.Equal(NotTranslatable, TieBreakerProblem(_sqlite.Items, b => b.WithTieBreaker(x => Shout(x.Name))));

	}

	[Fact]
	public void A_tie_breaker_the_model_cannot_judge_is_left_alone() {

		// No key to compare with, a computed key, and a row that is not the entity.
		Assert.Null(TieBreakerProblem(_sqlite.Views, b => b.WithTieBreaker(x => x.Name)));
		Assert.Null(TieBreakerProblem(_sqlite.Items, b => b.WithTieBreaker(x => x.Region + x.Name)));
		Assert.Null(TieBreakerProblem(_sqlite.Items.GroupBy(x => x.Region).Select(rows => new Total { Name = rows.Key, Count = rows.Count() }), b => b.WithTieBreaker(x => x.Name)));

	}

	[Fact]
	public void A_range_over_an_enum_stored_as_text_is_a_problem_wherever_the_enum_is() {

		var range = new[] { PaginateFilterOperator.Eq, PaginateFilterOperator.GreaterThan, PaginateFilterOperator.Between };

		var config = Config(b => b
			.Filterable("plain", x => x.TextLevel, range)
			.Filterable("nullable", x => x.MaybeTextLevel, range)
			.Filterable("nested", x => x.Detail.TextLevel, range)
			.FilterableMany("child", x => x.Children, child => child.TextLevel, range)
			.FilterableWhere<Level>("condition", (x, value) => value <= x.TextLevel)
			.Filterable("number", x => x.Level, range)
			.Filterable("equality", x => x.TextLevel)
		);

		var problems = config.FindProblems(_postgreSql.Items);

		Assert.All(problems, problem => Assert.Equal(TextOrderedEnum, problem.Kind));
		Assert.Equal(
			["Filter 'child' with $gt, $btw", "Filter 'condition' with $eq", "Filter 'nested' with $gt, $btw", "Filter 'nullable' with $gt, $btw", "Filter 'plain' with $gt, $btw"],
			problems.Select(problem => problem.Message[..problem.Message.IndexOf(':')])
		);

	}

	[Fact]
	public void A_name_declared_twice_for_one_purpose_is_reported_once() {

		var config = Config(b => b
			.Sortable("name", x => x.Alias).Sortable("name", x => x.Name)
			.Searchable("name", x => x.Alias).Searchable("name", x => x.Name)
			.Filterable("name", x => x.Alias).Filterable("NAME", x => x.Name).FilterableWhere<string>("NAME", (x, value) => x.Name == value)
			.Filterable("id", x => x.Id).Sortable("id", x => x.Id)
		);

		Assert.Equal(
			[
				new PaginateConfigProblem("name", DuplicateField, "Sort 'name': declared more than once; only the last declaration is used."),
				new PaginateConfigProblem("name", DuplicateField, "Search 'name': declared more than once; only the last declaration is used."),
				new PaginateConfigProblem("NAME", DuplicateField, "Filter 'NAME': declared more than once; only the last declaration is used.")
			],
			config.FindProblems(_postgreSql.Items)
		);

	}

	/// <summary>The rows of a configuration over a projection have no <c>DbSet</c>, which is why the check takes the source.</summary>
	[Fact]
	public void A_projected_source_is_checked_as_it_is() {

		var totals = _postgreSql.Items.GroupBy(x => x.Region).Select(rows => new Total { Name = rows.Key, Count = rows.Count() });
		var config = PaginateConfig<Total>.Create(b => b.WithLimits(10, 50).WithTieBreaker(x => x.Name).Sortable("count", x => x.Count).Filterable("count", x => x.Count).Sortable("shout", x => Shout(x.Name)));

		Assert.Equal("shout", Assert.Single(config.FindProblems(totals)).Field);

	}

	[Fact]
	public void A_source_that_cannot_be_checked_throws() {

		var config = Config(b => b.Sortable("name", x => x.Name));

		Assert.Throws<ArgumentNullException>("source", () => config.FindProblems(null!));
		Assert.Throws<ArgumentException>("source", () => config.FindProblems(new List<Item>().AsQueryable()));
		// Its own fault, so it is not repeated for every field.
		Assert.Throws<InvalidOperationException>(() => config.FindProblems(_postgreSql.Items.Where(x => Shout(x.Name) == "A")));

	}

	private static PaginateConfig<Item> Config(Func<PaginateConfigBuilder<Item>, PaginateConfigBuilder<Item>> declare) {
		return PaginateConfig<Item>.Create(b => declare(b.WithLimits(10, 50).WithTieBreaker(x => x.Id)));
	}

	private static PaginateConfigProblemKind? TieBreakerProblem<T>(IQueryable<T> source, Action<PaginateConfigBuilder<T>> declare) {
		var problem = PaginateConfig<T>.Create(b => declare(b.WithLimits(10, 50))).FindProblems(source).SingleOrDefault();
		Assert.Null(problem?.Field);

		return problem?.Kind;
	}

	private static string Shout(string? text) { return text + "!"; }

	private static Guid Mask(Guid key) { return key; }

	public enum Level {

		Low,
		Medium,
		High

	}

	public sealed record Sku(string Code);

	public sealed class Detail {
		public Level TextLevel { get; set; }
	}

	// Not an entity of its own: the enum of a child is declared here and mapped there.
	public abstract class Leveled {
		public Level TextLevel { get; set; }
	}

	public sealed class Child : Leveled {
		public int ItemId { get; set; }
		public int Line { get; set; }
		public string Note { get; set; } = "";
	}

	public sealed class ItemView {
		public string Name { get; set; } = "";
	}

	public sealed class Total {
		public string Name { get; set; } = "";
		public int Count { get; set; }
	}

	public sealed class Item {
		public int Id { get; set; }
		public Guid Key { get; set; }
		public string Name { get; set; } = "";
		public string Code { get; set; } = "";
		public string? Alias { get; set; }
		public string Region { get; set; } = "";
		public Level Level { get; set; }
		public Level TextLevel { get; set; }
		public Level? MaybeTextLevel { get; set; }
		public Detail Detail { get; set; } = new();
		public bool Active { get; set; }
		public DateTime At { get; set; }
		public DateTimeOffset Seen { get; set; }
		public DateOnly Day { get; set; }
		public TimeOnly Opens { get; set; }
		public TimeSpan Takes { get; set; }
		public char Letter { get; set; }
		public double Ratio { get; set; }
		public Uri? Site { get; set; }
		public Sku? Sku { get; set; }
		public List<string> Tags { get; set; } = [];
		public List<Level> Levels { get; set; } = [];
		public List<Child> Children { get; set; } = [];

		[NotMapped]
		public string Computed => Name + "x";
	}

	private sealed class CheckedContext(DbContextOptions<CheckedContext> options) : DbContext(options) {

		public DbSet<Item> Items => Set<Item>();
		public DbSet<Child> Children => Set<Child>();
		public DbSet<ItemView> Views => Set<ItemView>();

		protected override void OnModelCreating(ModelBuilder modelBuilder) {

			modelBuilder.Entity<Item>(item => {
				item.HasAlternateKey(x => x.Key);
				item.HasIndex(x => x.Code).IsUnique();
				item.HasIndex(x => x.Alias).IsUnique();
				item.HasIndex(x => new { x.Region, x.Name }).IsUnique();
				item.HasIndex(x => x.Region);
				item.Property(x => x.TextLevel).HasConversion<string>();
				item.Property(x => x.MaybeTextLevel).HasConversion<string>();
				item.Property(x => x.Sku).HasConversion(sku => sku!.Code, code => new Sku(code));
				item.ComplexProperty(x => x.Detail).Property(detail => detail.TextLevel).HasConversion<string>();
			});

			modelBuilder.Entity<Child>().HasKey(x => new { x.ItemId, x.Line });
			modelBuilder.Entity<Child>().Property(x => x.TextLevel).HasConversion<string>();
			modelBuilder.Entity<ItemView>().HasNoKey();

		}

	}

}
