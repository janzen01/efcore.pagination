using Janzen.Pagination.NodaTime;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using NodaTime;

namespace Janzen.Pagination.Tests;

/// <summary>
///     <c>WholeDays</c>: a date without a time stands for its whole day in the field's zone. The same rows and the same
///     criteria run over every type that holds a moment, in memory and on SQLite.
/// </summary>
public sealed class WholeDayTests : IAsyncLifetime {

	public sealed class Moment {

		public int Id { get; set; }

		public DateTime At { get; set; }

		public DateTime? MaybeAt { get; set; }

		public DateTimeOffset Offset { get; set; }

		public Instant Instant { get; set; }

		public LocalDateTime Local { get; set; }

		public int? ParentId { get; set; }

		public Moment? Parent { get; set; }

		public List<Moment> Children { get; set; } = [];

	}

	private sealed class MomentContext(DbContextOptions<MomentContext> options) : DbContext(options) {
		protected override void OnModelCreating(ModelBuilder modelBuilder) {
			modelBuilder.Entity<Moment>(entity => {
				entity.HasMany(moment => moment.Children).WithOne(moment => moment.Parent).HasForeignKey(moment => moment.ParentId);
				entity.Ignore(moment => moment.Instant);
				entity.Ignore(moment => moment.Local);
			});
		}
	}

	private readonly static TimeZoneInfo Prague = TimeZoneInfo.FindSystemTimeZoneById("Europe/Prague");

	private readonly static PaginateConfig<Moment> Config;

	static WholeDayTests() {
		PaginateNodaTime.Register();
		Config = PaginateConfig<Moment>.Create(b => b
			.WithLimits(50, 50)
			.WithTieBreaker(m => m.Id)
			.Filterable("at", m => m.At).WholeDays(Prague)
			.Filterable("maybeAt", m => m.MaybeAt).WholeDays(Prague)
			.Filterable("offset", m => m.Offset).WholeDays(Prague)
			.Filterable("instant", m => m.Instant).WholeDays(Prague)
			.Filterable("local", m => m.Local).WholeDays(Prague)
			.Filterable("parentAt", m => m.Parent!.At).WholeDays(Prague)
			.FilterableMany("childAt", m => m.Children, child => child.At).WholeDays(Prague)
			.Filterable("utcDay", m => m.At).WholeDays()
			.Filterable("plain", m => m.At)
		);
	}

	// Both edges of 2026-08-23 in Prague, which is UTC+2 then, and the end of its 23-hour and its 25-hour day.
	private readonly static DateTime[] Times = [
		new(2026, 8, 22, 21, 59, 59, DateTimeKind.Utc),
		new(2026, 8, 22, 22, 0, 0, DateTimeKind.Utc),
		new(2026, 8, 23, 21, 59, 59, DateTimeKind.Utc),
		new(2026, 8, 23, 22, 0, 0, DateTimeKind.Utc),
		new(2026, 3, 29, 21, 59, 59, DateTimeKind.Utc),
		new(2026, 3, 29, 22, 0, 0, DateTimeKind.Utc),
		new(2026, 10, 25, 22, 59, 59, DateTimeKind.Utc),
		new(2026, 10, 25, 23, 0, 0, DateTimeKind.Utc)
	];

	/// <summary>Row 9 has no value and no parent; the parent of rows 2 and 3 is row 1.</summary>
	private static List<Moment> Rows() {

		List<Moment> rows = [
			.. Times.Select((at, index) => new Moment {
				Id = index + 1,
				At = at,
				MaybeAt = at,
				Offset = new DateTimeOffset(at),
				Instant = Instant.FromDateTimeUtc(at),
				Local = LocalDateTime.FromDateTime(at)
			})
		];
		rows.Add(new Moment { Id = 9, At = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc) });

		foreach (var child in rows[1..3]) {
			child.ParentId = 1;
			child.Parent = rows[0];
			rows[0].Children.Add(child);
		}

		return rows;

	}

	private readonly SqliteConnection _connection = new("DataSource=:memory:");

	private MomentContext CreateContext() { return new MomentContext(new DbContextOptionsBuilder<MomentContext>().UseSqlite(_connection).Options); }

	public async ValueTask InitializeAsync() {
		await _connection.OpenAsync();
		await using var context = CreateContext();
		await context.Database.EnsureCreatedAsync();
		context.AddRange(Rows());
		await context.SaveChangesAsync();
	}

	public ValueTask DisposeAsync() { return _connection.DisposeAsync(); }

	private static int[] InMemory(PaginateQuery request, PaginateConfig<Moment>? config = null) {
		return [.. Rows().AsQueryable().ApplyPaginateFilters(request, config ?? Config).Query.Select(m => m.Id)];
	}

	private int[] OnSqlite(PaginateQuery request) {
		using var context = CreateContext();
		return [.. context.Set<Moment>().ApplyPaginateFilters(request, Config).Query.Select(m => m.Id).Order()];
	}

	[Theory]
	[InlineData("$eq:2026-08-23", new[] { 2, 3 })]
	[InlineData("$btw:2026-08-23,2026-08-23", new[] { 2, 3 })]
	[InlineData("$btw:2026-03-30,2026-08-23", new[] { 1, 2, 3, 6 })]
	[InlineData("$gt:2026-08-23", new[] { 4, 7, 8 })]
	[InlineData("$gte:2026-08-23", new[] { 2, 3, 4, 7, 8 })]
	[InlineData("$lt:2026-08-23", new[] { 1, 5, 6 })]
	[InlineData("$lte:2026-08-23", new[] { 1, 2, 3, 5, 6 })]
	[InlineData("$in:2026-03-29,2026-10-25", new[] { 5, 7 })]
	// A value with a time keeps its meaning, alone and beside a date.
	[InlineData("$eq:2026-08-23T22:00:00Z", new[] { 4 })]
	[InlineData("$btw:2026-08-23,2026-08-23T22:00:00Z", new[] { 2, 3, 4 })]
	[InlineData("$in:2026-08-23,2026-10-25T23:00:00Z,2026-03-29,2026-03-29T22:00:00Z", new[] { 2, 3, 5, 6, 8 })]
	// The space after a comma is a common slip, and midnight would drop the last day without a word.
	[InlineData("$btw:2026-08-23, 2026-08-23", new[] { 2, 3 })]
	[InlineData("$lte:9999-12-31", new[] { 1, 2, 3, 4, 5, 6, 7, 8 })]
	[InlineData("$gte:0001-01-01", new[] { 1, 2, 3, 4, 5, 6, 7, 8 })]
	[InlineData("$btw:0001-01-01,9999-12-31", new[] { 1, 2, 3, 4, 5, 6, 7, 8 })]
	[InlineData("$gt:9999-12-31", new int[0])]
	[InlineData("$lt:0001-01-01", new int[0])]
	public void A_date_stands_for_its_whole_day(string criterion, int[] expected) {

		foreach (string field in new[] { "at", "offset", "instant", "maybeAt" }) {
			// Row 9 is there for the nullable field; elsewhere its value is an ordinary old one.
			Assert.Equal(expected, InMemory(Query.Filter(field, criterion)).Where(id => id != 9));
		}

		Assert.Equal(expected, OnSqlite(Query.Filter("at", criterion)).Where(id => id != 9));
		// Not filtered here, so a row without a value has to stay out by itself.
		Assert.Equal(expected, InMemory(Query.Filter("maybeAt", criterion)));
		Assert.Equal(expected, OnSqlite(Query.Filter("maybeAt", criterion)));

	}

	[Theory]
	[InlineData("$not:$eq:2026-08-23", new[] { 1, 4, 5, 6, 7, 8, 9 })]
	[InlineData("$not:$in:2026-03-29,2026-10-25", new[] { 1, 2, 3, 4, 6, 8, 9 })]
	[InlineData("$not:$lte:9999-12-31", new[] { 9 })]
	public void A_negated_day_covers_the_rows_without_a_value(string criterion, int[] expected) {
		Assert.Equal(expected, InMemory(Query.Filter("maybeAt", criterion)));
		Assert.Equal(expected, OnSqlite(Query.Filter("maybeAt", criterion)));
	}

	[Theory]
	[InlineData("parentAt", "$eq:2026-08-22", new[] { 2, 3 })]
	[InlineData("parentAt", "$gte:0001-01-01", new[] { 2, 3 })]
	[InlineData("childAt", "$eq:2026-08-23", new[] { 1 })]
	[InlineData("childAt", "$in:2026-08-22,2026-08-24", new int[0])]
	public void A_day_works_behind_a_navigation_and_in_a_collection(string field, string criterion, int[] expected) {
		Assert.Equal(expected, InMemory(Query.Filter(field, criterion)));
		Assert.Equal(expected, OnSqlite(Query.Filter(field, criterion)));
	}

	[Fact]
	public void Without_a_zone_the_day_is_the_UTC_one_and_a_local_time_has_a_day_of_its_own() {
		Assert.Equal([3, 4], InMemory(Query.Filter("utcDay", "$eq:2026-08-23")));
		Assert.Equal([3, 4], InMemory(Query.Filter("local", "$eq:2026-08-23")));
	}

	[Fact]
	public void A_field_that_did_not_ask_for_it_still_reads_a_date_as_midnight() {
		Assert.Empty(InMemory(Query.Filter("plain", "$eq:2026-08-23")));
		Assert.Equal([1, 2, 5, 6, 9], InMemory(Query.Filter("plain", "$lte:2026-08-23")));
	}

	/// <summary>Nothing but the bare column may stand on the left, or an index on it is of no use.</summary>
	[Fact]
	public void The_query_compares_the_bare_column_with_two_parameters() {

		using var context = CreateContext();
		string sql = SqlText.Statement(context.Set<Moment>().ApplyPaginateFilters(Query.Filter("at", "$eq:2026-08-23"), Config).Query.ToQueryString());

		Assert.EndsWith("""WHERE "m"."At" >= @p AND "m"."At" < @p1""", sql, StringComparison.Ordinal);

	}

	/// <summary>
	///     A zone made up for the purpose, so the test does not depend on the rules a machine has installed: on April 10 the
	///     clock goes from 00:00 to 01:00, and on October 10 from 01:00 back to 00:00.
	/// </summary>
	[Fact]
	public void A_day_starts_at_its_first_moment_where_midnight_is_missing_or_comes_twice() {

		var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
			DateTime.MinValue.Date,
			DateTime.MaxValue.Date,
			TimeSpan.FromHours(1),
			TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 0, 0, 0), 4, 10),
			TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 1, 0, 0), 10, 10)
		);
		var zone = TimeZoneInfo.CreateCustomTimeZone("Midnight change", TimeSpan.Zero, null, null, null, [rule]);
		var config = PaginateConfig<Moment>.Create(b => b.WithLimits(50, 50).WithTieBreaker(m => m.Id).Filterable("at", m => m.At).WholeDays(zone));

		DateTime[] times = [
			new(2026, 4, 9, 23, 59, 59, DateTimeKind.Utc), new(2026, 4, 10, 0, 0, 0, DateTimeKind.Utc),
			new(2026, 10, 9, 22, 59, 59, DateTimeKind.Utc), new(2026, 10, 9, 23, 0, 0, DateTimeKind.Utc)
		];
		var rows = times.Select((at, index) => new Moment { Id = index + 1, At = at }).AsQueryable();

		Assert.Equal([2, 4], rows.ApplyPaginateFilters(Query.Filter("at", "$in:2026-04-10,2026-10-10"), config).Query.Select(m => m.Id));

	}

	[Fact]
	public async Task Days_in_a_list_are_added_up_over_the_request() {

		var config = PaginateConfig<Moment>.Create(b => b
			.WithLimits(50, 50)
			.WithGuards(maxFilterValues: 3)
			.WithTieBreaker(m => m.Id)
			.Filterable("at", m => m.At).WholeDays()
			.Filterable("maybeAt", m => m.MaybeAt).WholeDays()
		);

		// A day is two conditions; a value with a time shares one parameter with the others and is not counted.
		_ = InMemory(Query.Filter("at", "$in:2026-08-23,2026-08-24", "$in:2026-08-25,2026-08-23T10:00:00Z,2026-08-23T11:00:00Z"), config);

		const string message = "Too many days in '$in'; at most 3 are allowed in one request.";
		Assert.Equal(message, await Rejects(Query.Filter("at", "$in:2026-08-23,2026-08-24", "$or:$in:2026-08-25,2026-08-26")));
		Assert.Equal(message, await Rejects(Query.Filters(("at", "$in:2026-08-23,2026-08-24"), ("maybeAt", "$in:2026-08-25,2026-08-26"))));

		async Task<string> Rejects(PaginateQuery request) {
			var exception = await Assert.ThrowsAsync<PaginateQueryException>(() => Rows().AsQueryable().PaginateMapAsync(request, config, m => m.Id, ct: TestContext.Current.CancellationToken));
			Assert.Equal(PaginateQueryError.TooManyFilterValues, exception.Code);
			return exception.Message;
		}

	}

	[Fact]
	public void A_field_without_a_date_and_a_time_is_refused_when_the_configuration_is_built() {

		Refused<string>(b => b.Filterable("name", p => p.Name).WholeDays());
		Refused<int>(b => b.Filterable("rank", p => p.Rank).WholeDays());
		Refused<DateOnly>(b => b.Filterable("releasedOn", p => p.ReleasedOn).WholeDays());
		Refused<TimeOnly>(b => b.Filterable("opensAt", p => p.OpensAt).WholeDays());
		Refused<ProductStatus>(b => b.Filterable("status", p => p.Status).WholeDays());

		// A day of its own already, and a type NodaTime gives no order.
		Refused<LocalDate>(b => b.Filterable("day", p => LocalDate.FromDateOnly(p.ReleasedOn)).WholeDays());
		Refused<OffsetDateTime>(b => b.Filterable("scheduled", p => OffsetDateTime.FromDateTimeOffset(p.CreatedAt), PaginateFilterOperator.Eq).WholeDays());

		static void Refused<T>(Action<PaginateConfigBuilder<Product>> field) {
			var exception = Assert.Throws<InvalidOperationException>(() => Build(field));
			Assert.Contains($"is of type '{typeof(T).Name}'", exception.Message, StringComparison.Ordinal);
		}

	}

	[Fact]
	public void The_call_belongs_right_after_a_filterable_field() {

		Assert.Throws<InvalidOperationException>(() => Build(b => b.WholeDays()));
		Assert.Throws<InvalidOperationException>(() => Build(b => b.Filterable("createdAt", p => p.CreatedAt).Sortable("createdAt", p => p.CreatedAt).WholeDays()));
		Assert.Throws<ArgumentNullException>(() => Build(b => b.Filterable("createdAt", p => p.CreatedAt).WholeDays(null!)));

		var config = Build(b => b.Filterable("createdAt", p => p.CreatedAt).ShowBadge("Admin").When(true).WholeDays(Prague));
		Assert.Equal(Prague, Assert.Single(config.FilterableFields).WholeDayZone);

	}

	private static PaginateConfig<Product> Build(Action<PaginateConfigBuilder<Product>> field) {
		return PaginateConfig<Product>.Create(b => {
			b.WithLimits(50, 50).WithTieBreaker(p => p.Id);
			field(b);
		});
	}

}
