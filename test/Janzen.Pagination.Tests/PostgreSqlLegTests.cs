using Janzen.Pagination.EntityFrameworkCore.DependencyInjection;
using Janzen.Pagination.EntityFrameworkCore.Like;
using Janzen.Pagination.PostgreSql;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using System.Data.Common;

namespace Janzen.Pagination.Tests;

/// <summary>
///     A real PostgreSQL server, seeded with the same rows as the SQLite leg plus the literal-backslash row.
///     The connection string comes from the <c>JANZEN_TEST_POSTGRES</c> environment variable; absent, the
///     fixture initializes nothing and every test in <see cref="PostgreSqlLegTests" /> is gated off.
/// </summary>
/// <remarks>
///     The tests drop and recreate a database of their own, named after the one the connection string names, and
///     never touch that one. The name goes in front because PostgreSQL cuts a name at 63 bytes: a long one would
///     lose an ending and become the caller's database again.
/// </remarks>
public sealed class PostgreSqlFixture : IAsyncLifetime {

	public const string ConnectionStringVariable = "JANZEN_TEST_POSTGRES";

	private DbContextOptions<TestDbContext>? _options;

	public static string? ConnectionString => Environment.GetEnvironmentVariable(ConnectionStringVariable);

	public static bool IsAvailable => !string.IsNullOrWhiteSpace(ConnectionString);

	public async ValueTask InitializeAsync() {

		if (!IsAvailable) return;

		var target = new NpgsqlConnectionStringBuilder(ConnectionString);
		target.Database = "pagination_tests_" + target.Database;

		_options = new DbContextOptionsBuilder<TestDbContext>().UseNpgsql(target.ConnectionString).Options;

		await using var context = CreateContext();
		await context.Database.EnsureDeletedAsync();
		await context.Database.EnsureCreatedAsync();
		// The backslash row comes along so "a literal escape character survives" is assertable against a real
		// ESCAPE implementation, which is the half of the escaping story SQLite answers differently.
		context.Products.AddRange(PatternEscapingTests.Rows());
		await context.SaveChangesAsync();

	}

	public TestDbContext CreateContext() { return new TestDbContext(_options!); }

	public ValueTask DisposeAsync() { return ValueTask.CompletedTask; }

}

/// <summary>
///     The four things about this library that only a real PostgreSQL can answer, and that SQLite does not merely
///     answer less precisely but answers <i>differently</i>: which keyword the pattern operators emit, whether
///     matching is case-sensitive, whether a caller's wildcard survives a genuine <c>ESCAPE '\'</c>, and what
///     happens to a nul byte. Two of them — the case contract and the nul byte — reached a public release
///     because SQLite cannot see them.
/// </summary>
/// <remarks>
///     Gated on <see cref="PostgreSqlFixture.ConnectionStringVariable" /> rather than skipped by hand: the CI job
///     sets that variable unconditionally from its service container, so in the only place that decides whether
///     code merges there is nothing to skip. A contributor with no server runs the suite they run today.
///     <para>
///         The class swaps <see cref="PaginateLikeDefaults.Strategy" />, a process-wide mutable static, which is
///         why it joins the <c>LikeDefaults</c> collection and restores the previous value on the way out.
///     </para>
/// </remarks>
[Collection("LikeDefaults")]
public sealed class PostgreSqlLegTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>, IDisposable {

	public const string Gate = "Set " + PostgreSqlFixture.ConnectionStringVariable + " to a PostgreSQL connection string to run this leg.";

	private readonly IPaginateLikeStrategy _previous = PaginateLikeDefaults.Strategy;

	public static bool IsAvailable => PostgreSqlFixture.IsAvailable;

	public void Dispose() { PaginateLikeDefaults.Strategy = _previous; }

	private static void UsePostgreSql() { new ServiceCollection().AddPagination(p => p.UsePostgreSql()); }

	/// <summary>The four request shapes that reach a pattern predicate: three operators plus the search term.</summary>
	private static PaginateQuery Pattern(string token) {
		return token == "search" ? Query.Search("wid") : Query.Filter("name", token + ":wid");
	}

	private async Task<int[]> Ids(PaginateQuery request) {
		await using var context = fixture.CreateContext();
		var page = await context.Products.AsNoTracking().PageAsync<ProductDto>(request);
		return [.. page.Items.Select(item => item.Id)];
	}

	private string Sql(PaginateQuery request) {
		using var context = fixture.CreateContext();
		return context.Products.AsNoTracking().ApplyPaginateFilters(request, TestData.Config).Query.ToQueryString();
	}

	[Fact(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	public void The_database_the_connection_string_names_is_not_the_one_the_tests_drop() {
		using var context = fixture.CreateContext();
		Assert.NotEqual(new NpgsqlConnectionStringBuilder(PostgreSqlFixture.ConnectionString).Database, context.Database.GetDbConnection().Database);
	}

	[Theory(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	[InlineData("$ilike")]
	[InlineData("$sw")]
	[InlineData("$contains")]
	[InlineData("search")]
	public void Only_UsePostgreSql_emits_native_ilike(string token) {

		// SQLite has no ILIKE at all, so this pair cannot be observed there: the native form does not translate
		// and the query fails before it runs.
		string portable = Sql(Pattern(token));

		Assert.Contains(" LIKE ", portable, StringComparison.Ordinal);
		Assert.DoesNotContain("ILIKE", portable, StringComparison.Ordinal);

		UsePostgreSql();

		string native = Sql(Pattern(token));

		Assert.Contains(" ILIKE ", native, StringComparison.Ordinal);
		Assert.Contains(@"ESCAPE '\'", native, StringComparison.Ordinal);

	}

	[Fact(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	public async Task The_portable_strategy_is_case_sensitive_on_postgresql_and_UsePostgreSql_is_not() {

		// The rows differ only in case: APPLE is 7, "apple pie" is 8. This is the divergence the suite could not
		// see — the in-memory leg matches both (hard-coded OrdinalIgnoreCase) and SQLite's LIKE matches both
		// (ASCII case-insensitive by default), so only a real PostgreSQL distinguishes the two strategies.
		int[] portable = await Ids(Query.Filter("name", "$ilike:apple"));

		UsePostgreSql();

		int[] native = await Ids(Query.Filter("name", "$ilike:apple"));

		Assert.Equal([8], portable);
		Assert.Equal([7, 8], native);

	}

	[Theory(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	[InlineData("$ilike:50% off", new[] { 4 })]
	[InlineData("$ilike:50_ off", new int[0])]
	[InlineData(@"$ilike:a\bc", new[] { 9 })]
	[InlineData("$ilike:a%c", new int[0])]
	public async Task A_wildcard_in_the_value_stays_literal_under_native_ilike(string criterion, int[] expected) {

		// Against a server that genuinely honors ESCAPE, not against the emitted pattern string. Both directions
		// are here on purpose: the negative cases fail if a metacharacter stays live, and the positive ones fail
		// if the escaping eats a character the caller meant literally.
		UsePostgreSql();

		Assert.Equal(expected, await Ids(Query.Filter("name", criterion)));

	}

	[Theory(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	[InlineData("$eq:a\0b")]
	[InlineData("$ilike:a\0b")]
	[InlineData("$in:ok,a\0b")]
	public async Task A_nul_byte_never_reaches_the_server(string criterion) {

		// PostgreSQL answers 22021 "invalid byte sequence for encoding UTF8: 0x00" and the caller gets a 500,
		// because a PostgresException is not a PaginateQueryException and nothing in the pipeline converts it.
		// The guard sits in the parsing layer, above every provider; this is the leg that proves it has to.
		UsePostgreSql();

		Assert.Equal("Filter 'name' must not contain a null character.", await Assertions.RejectsAsync(() => Ids(Query.Filter("name", criterion))));

	}

	/// <summary>The rows are at midnight in UTC, which in New York is still the evening before.</summary>
	[Theory(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	[InlineData("createdAt", "$eq:2026-01-02", new[] { 2 })]
	[InlineData("createdAt", "$in:2026-01-02,2026-01-04,2026-01-02T00:00:00Z", new[] { 1, 2, 4 })]
	[InlineData("createdAt", "$btw:2026-01-02,2026-01-04", new[] { 2, 3, 4 })]
	[InlineData("discontinuedAt", "$lte:9999-12-31", new[] { 6 })]
	[InlineData("discontinuedAt", "$gte:0001-01-01", new[] { 6 })]
	public async Task A_date_stands_for_its_whole_day(string field, string criterion, int[] expected) {

		var newYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
		var config = PaginateConfig<Product>.Create(b => b
			.WithLimits(50, 50)
			.WithTieBreaker(p => p.Id)
			.Filterable("createdAt", p => p.CreatedAt).WholeDays(newYork)
			.Filterable("discontinuedAt", p => p.DiscontinuedAt).WholeDays(newYork)
		);

		await using var context = fixture.CreateContext();
		var ids = await context.Products.ApplyPaginateFilters(Query.Filter(field, criterion), config).Query.Where(p => p.Id <= 8).Select(p => p.Id).Order().ToArrayAsync(TestContext.Current.CancellationToken);

		Assert.Equal(expected, ids);

	}

	[Fact(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	public async Task A_search_term_carrying_a_nul_byte_never_reaches_the_server() {
		UsePostgreSql();

		Assert.Equal("Search term must not contain a null character.", await Assertions.RejectsAsync(() => Ids(Query.Search("wid\0get"))));
	}

	/// <summary>A context whose model names an <c>unaccent</c> of its own, the way the guide maps an indexable one.</summary>
	private sealed class UnaccentDbContext(DbContextOptions<UnaccentDbContext> options) : DbContext(options) {

		public DbSet<Product> Products => Set<Product>();

		public static string FUnaccent(string text) { throw new NotSupportedException(); }

		protected override void OnModelCreating(ModelBuilder modelBuilder) { modelBuilder.HasDbFunction(() => FUnaccent(default!)).HasName("f_unaccent"); }

	}

	/// <summary>
	///     The extension, the wrapper, and the rows live in one transaction, which the context rolls back when it is disposed,
	///     so no other test sees them.
	/// </summary>
	private async Task<UnaccentDbContext> CreateUnaccentContext() {

		var cancellationToken = TestContext.Current.CancellationToken;
		string connectionString;
		await using (var other = fixture.CreateContext()) connectionString = other.Database.GetConnectionString()!;

		var context = new UnaccentDbContext(new DbContextOptionsBuilder<UnaccentDbContext>().UseNpgsql(connectionString).Options);
		await context.Database.BeginTransactionAsync(cancellationToken);
		await context.Database.ExecuteSqlRawAsync(
			"""
			CREATE EXTENSION unaccent;
			CREATE FUNCTION f_unaccent(text) RETURNS text LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE
			AS $$ SELECT public.unaccent('public.unaccent', $1) $$;
			""",
			cancellationToken
		);

		string[] names = ["Novák", "NOVÁKOVÁ", "Příbram 5\uFF05", "a\uFF3Fb", "axb", "c\uFF3Cd", "Müller"];
		context.Products.AddRange(names.Select((name, index) => new Product { Id = 101 + index, Name = name, Status = ProductStatus.Active, Rank = 1 }));
		await context.SaveChangesAsync(cancellationToken);

		return context;

	}

	private static PaginateConfig<Product> UnaccentConfig(IPaginateLikeStrategy strategy) {

		return PaginateConfig<Product>.Create(b => b
			.WithLimits(50, 50)
			.WithTieBreaker(p => p.Id)
			.WithLikeStrategy(strategy)
			.Searchable("name", p => p.Name)
			.Filterable("name", p => p.Name, PaginateFilterOperator.Eq, PaginateFilterOperator.ILike, PaginateFilterOperator.StartsWith, PaginateFilterOperator.Contains)
		);

	}

	/// <summary>
	///     Rows 4, 5, and 9 of the shared data hold a literal <c>%</c>, <c>_</c>, and <c>\</c>. The fullwidth form of each
	///     has to find that row and its own, and never the whole table.
	/// </summary>
	[Theory(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	[InlineData("search:novak", new[] { 101, 102 })]
	[InlineData("search:nováková", new[] { 102 })]
	[InlineData("search:Nova\u0301k", new[] { 101, 102 })]
	[InlineData("search:pribram", new[] { 103 })]
	[InlineData("search:muller", new[] { 107 })]
	[InlineData("search:mueller", new int[0])]
	[InlineData("search:\u0301", new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 101, 102, 103, 104, 105, 106, 107 })]
	[InlineData("$ilike:NOVAK", new[] { 101, 102 })]
	[InlineData("$sw:nov", new[] { 101, 102 })]
	[InlineData("$contains:ribr", new[] { 103 })]
	[InlineData("$eq:Novak", new int[0])]
	[InlineData("$eq:Novák", new[] { 101 })]
	[InlineData("$ilike:\uFF05", new[] { 4, 103 })]
	[InlineData("$ilike:a\uFF3Fb", new[] { 5, 104 })]
	[InlineData("search:\uFF3C", new[] { 9, 106 })]
	public async Task Unaccent_finds_text_regardless_of_diacritics(string criterion, int[] expected) {

		await using var context = await CreateUnaccentContext();
		var request = criterion.StartsWith("search:", StringComparison.Ordinal) ? Query.Search(criterion["search:".Length..]) : Query.Filter("name", criterion);

		foreach (var strategy in new[] { NpgsqlLikeStrategies.Unaccent, NpgsqlLikeStrategies.UnaccentWith(text => UnaccentDbContext.FUnaccent(text)) }) {
			var page = await context.Products.AsNoTracking().PageAsync<ProductDto>(request, UnaccentConfig(strategy));
			Assert.Equal(expected, page.Items.Select(item => item.Id));
		}

	}

	[Fact(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	public async Task An_index_over_the_wrapper_serves_the_search() {

		await using var context = await CreateUnaccentContext();
		var cancellationToken = TestContext.Current.CancellationToken;
		await context.Database.ExecuteSqlRawAsync("""CREATE EXTENSION pg_trgm; CREATE INDEX name_trgm ON "Products" USING gin (f_unaccent("Name") gin_trgm_ops); SET LOCAL enable_seqscan = off;""", cancellationToken);

		var strategy = NpgsqlLikeStrategies.UnaccentWith(text => UnaccentDbContext.FUnaccent(text));
		await using var command = context.Products.ApplyPaginateFilters(Query.Search("pribram"), UnaccentConfig(strategy)).Query.CreateDbCommand();
		Assert.Contains(@"f_unaccent(p.""Name"") ILIKE f_unaccent(@p)", command.CommandText, StringComparison.Ordinal);

		var plan = await Explain(command, cancellationToken);

		Assert.Contains(plan, line => line.Contains("name_trgm", StringComparison.Ordinal));

	}

	[Fact(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	public async Task The_strategy_names_every_character_the_server_turns_into_a_wildcard() {

		await using var context = await CreateUnaccentContext();

		var characters = await context.Database.SqlQuery<string>(
			$"""
			SELECT chr(code) AS "Value" FROM generate_series(1, 1114111) AS code
			WHERE code NOT BETWEEN 55296 AND 57343 AND chr(code) NOT IN ('%', '_', '\') AND unaccent(chr(code)) ~ '[%_\\]'
			ORDER BY code
			"""
		).ToListAsync(TestContext.Current.CancellationToken);

		Assert.Equal(string.Concat(characters), NpgsqlLikeStrategies.Unaccent.WildcardLookalikes);

	}

	[Theory(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	[MemberData(nameof(NullOrderTests.Orders), MemberType = typeof(NullOrderTests))]
	public async Task Nulls_go_where_the_configuration_puts_them(string field, string direction, PaginateNullOrder order, int[] expected) {

		await using var context = fixture.CreateContext();
		var page = await context.Products.AsNoTracking().Where(p => p.Id <= 8)
			.PageAsync<ProductDto>(Query.Sort($"{field}:{direction}"), NullOrderTests.Config(b => b.WithDefaultNullOrder(order)));

		Assert.Equal(expected, page.Items.Select(item => item.Id));

	}

	/// <summary>The index of docs/src/recipes/performance/. The transaction is never committed, so it leaves with the context.</summary>
	[Fact(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	public async Task An_index_over_the_null_test_and_the_column_serves_the_sort() {

		var cancellationToken = TestContext.Current.CancellationToken;
		await using var context = fixture.CreateContext();
		await context.Database.BeginTransactionAsync(cancellationToken);
		await context.Database.ExecuteSqlRawAsync("""CREATE INDEX retired_nulls_last ON "Products" (("RetiredOn" IS NULL), "RetiredOn" DESC, "Id"); SET LOCAL enable_seqscan = off; SET LOCAL enable_sort = off;""", cancellationToken);

		await using var command = context.Products.ApplyPagination(Query.Sort("retiredOn:DESC"), NullOrderTests.Config(b => b.WithDefaultNullOrder(PaginateNullOrder.Last))).Query.CreateDbCommand();
		var plan = await Explain(command, cancellationToken);

		Assert.Contains(plan, line => line.Contains("Index Scan using retired_nulls_last", StringComparison.Ordinal));
		Assert.DoesNotContain(plan, line => line.Contains("Sort", StringComparison.Ordinal));

	}

	/// <summary>The term, field, and rows of the memory and SQLite legs, read with <c>ILIKE</c>, because the rows differ in case.</summary>
	[Theory(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	[MemberData(nameof(SearchModeTests.WordCases), MemberType = typeof(SearchModeTests))]
	public async Task Every_word_has_to_be_found_in_some_field(string term, int[] expected) {

		UsePostgreSql();

		await using var context = fixture.CreateContext();
		var page = await context.Products.AsNoTracking().Where(p => p.Id <= 8).PageAsync<ProductDto>(Query.Search(term), SearchModeTests.Words());

		Assert.Equal(expected, page.Items.Select(item => item.Id));

	}

	[Theory(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	[MemberData(nameof(SearchModeTests.ValueCases), MemberType = typeof(SearchModeTests))]
	public async Task A_value_field_is_found_by_its_whole_value(string field, string term, int[] expected) {

		await using var context = fixture.CreateContext();
		var page = await context.Products.AsNoTracking().Where(p => p.Id <= 8).PageAsync<ProductDto>(Query.Search(term, field), SearchModeTests.Values);

		Assert.Equal(expected, page.Items.Select(item => item.Id));

	}

	[Theory(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	[MemberData(nameof(ConditionFilterTests.Cases), MemberType = typeof(ConditionFilterTests))]
	public async Task A_condition_filters_like_any_other_field(string field, string[] criteria, int[] expected) {

		UsePostgreSql();

		await using var context = fixture.CreateContext();
		var page = await context.Products.AsNoTracking().Where(p => p.Id <= 8).PageAsync<ProductDto>(Query.Filter(field, criteria), ConditionFilterTests.Config());

		Assert.Equal(expected, page.Items.Select(item => item.Id));

	}

	/// <summary>The full-text field of docs/src/integrations/postgresql/, which has to take whatever a caller types.</summary>
	[Theory(Skip = Gate, SkipUnless = nameof(IsAvailable))]
	[InlineData("pie apple", new[] { 8 })]
	[InlineData("appl", new int[0])]
	[InlineData("apple -pie", new[] { 7 })]
	[InlineData("\"apple & | ! (", new[] { 7, 8 })]
	public async Task A_condition_reaches_the_full_text_search_of_the_database(string term, int[] expected) {

		var config = PaginateConfig<Product>.Create(b => b
			.WithLimits(50, 50)
			.WithTieBreaker(p => p.Id)
			.SearchableWhere("text", (p, value) => EF.Functions.ToTsVector("simple", p.Name).Matches(EF.Functions.WebSearchToTsQuery("simple", value)))
		);

		await using var context = fixture.CreateContext();
		var page = await context.Products.AsNoTracking().PageAsync<ProductDto>(Query.Search(term), config);

		Assert.Equal(expected, page.Items.Select(item => item.Id));

	}

	private static async Task<List<string>> Explain(DbCommand command, CancellationToken cancellationToken) {

#pragma warning disable CA2100 // the text is EF Core's own, with its parameters still attached
		command.CommandText = "EXPLAIN " + command.CommandText;
#pragma warning restore CA2100

		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		var plan = new List<string>();
		while (await reader.ReadAsync(cancellationToken)) plan.Add(reader.GetString(0));

		return plan;

	}

}
