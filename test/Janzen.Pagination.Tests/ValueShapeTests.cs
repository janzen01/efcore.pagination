using Janzen.Pagination.EntityFrameworkCore.Engine;
using Janzen.Pagination.EntityFrameworkCore.Like;
using Janzen.Pagination.NodaTime;

using Microsoft.EntityFrameworkCore;

using NodaTime;

using System.Globalization;
using System.Linq.Expressions;

namespace Janzen.Pagination.Tests;

/// <summary>
///     Filters over value and collection shapes, asked in memory, on EF Core's in-memory provider, on SQLite, and on
///     PostgreSQL, which have to give one answer. Every case runs on each leg, unless its region says why not; the PostgreSQL one is skipped where
///     no server is configured.
/// </summary>
public sealed class ValueShapeTests(ValueShapeFixture fixture) : IClassFixture<ValueShapeFixture> {

	private readonly static PaginateConfig<ValueShape> Config = PaginateConfig<ValueShape>.Create(b => b
		.WithLimits(50, 50)
		.WithGuards(maxFilterValues: 900)
		.WithTieBreaker(s => s.Id)
		.Filterable("numbers", s => s.Numbers, PaginateFilterOperator.Contains)
		.Filterable("labels", s => s.Labels, PaginateFilterOperator.Contains)
		.Filterable("storedTimes", s => s.StoredTimes, PaginateFilterOperator.Contains)
		.Filterable("storedMoments", s => s.StoredMoments, PaginateFilterOperator.Contains)
		.Filterable("childNames", s => s.Children.Select(c => c.Name), PaginateFilterOperator.Contains)
		.Filterable("childTimes", s => s.Children.Select(c => c.Time), PaginateFilterOperator.Contains)
		.Filterable("childRecorded", s => s.Children.Select(c => c.Recorded), PaginateFilterOperator.Contains)
		// The same projection spelled through Queryable, which EF Core translates to the same SQL.
		.Filterable("queriedTimes", s => s.Children.AsQueryable().Select(c => c.Time), PaginateFilterOperator.Contains)
		.Filterable("childWeights", s => s.Children.Select(c => c.Weight), PaginateFilterOperator.Contains)
		.Filterable("childRatios", s => s.Children.Select(c => c.Ratio), PaginateFilterOperator.Contains)
		.Filterable("childSerials", s => s.Children.Select(c => c.Serial), PaginateFilterOperator.Contains)
		.Filterable("childSlots", s => s.Children.Select(c => c.Slot), PaginateFilterOperator.Contains)
		.Filterable("childMaybeSlots", s => s.Children.Select(c => c.MaybeSlot), PaginateFilterOperator.Contains)
		.Filterable("childLoads", s => s.Children.Select(c => c.Load), PaginateFilterOperator.Contains)
		.Filterable("childTallies", s => s.Children.Select(c => c.Tally), PaginateFilterOperator.Contains)
		.Filterable("childCodes", s => s.Children.Select(c => c.Code), PaginateFilterOperator.Contains)
		.Filterable("distinctCodes", s => s.Children.Select(c => c.Code).Distinct(), PaginateFilterOperator.Contains)
		.FilterableMany("childNick", s => s.Children, c => c.Nick, PaginateFilterOperator.Eq)
		.FilterableMany("childMarks", s => s.Children, c => c.Marks, PaginateFilterOperator.Contains)
		.Filterable("at", s => s.At, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.Filterable("maybeAt", s => s.MaybeAt, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.Filterable("length", s => s.Length, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.FilterableMany("childTime", s => s.Children, c => c.Time, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.FilterableMany("childWeight", s => s.Children, c => c.Weight, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.FilterableMany("childRatio", s => s.Children, c => c.Ratio, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.FilterableMany("childSerial", s => s.Children, c => c.Serial, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.FilterableMany("projectedTime", s => s.Children.Select(c => c.Time), time => time, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.FilterableMany("storedTime", s => s.StoredTimes, time => time, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.FilterableMany("storedWeight", s => s.StoredWeights, weight => weight, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.FilterableMany("maybeStoredTime", s => s.MaybeStoredTimes, time => time!.Value, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.FilterableMany("castStoredTime", s => s.MaybeStoredTimes, time => (TimeOnly)time!, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.FilterableMany("liftedStoredTime", s => s.StoredTimes, time => (TimeOnly?)time, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.Filterable("liftedAt", s => (TimeOnly?)s.At, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.Filterable("latestStoredTime", s => s.StoredTimes.Max(time => (TimeOnly?)time), PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.Filterable("noteTime", s => s.Note!.Time, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.Filterable("noteWeight", s => s.Note!.Weight, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.Filterable("mark", s => s.Mark, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.Filterable("planned", s => s.Planned, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.Filterable("maybePlanned", s => s.MaybePlanned, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.Filterable("recorded", s => s.Recorded)
		.Filterable("maybeRecorded", s => s.MaybeRecorded)
		.Filterable("zoned", s => s.Zoned)
	);

	static ValueShapeTests() {
		PaginateNodaTime.Register();
		PaginateTypeSupport.RegisterValueParser(typeof(Slot), value => new Slot(TimeOnly.Parse(value, CultureInfo.InvariantCulture)));
		PaginateTypeSupport.RegisterValueParser(typeof(Load), value => new Load(float.Parse(value, CultureInfo.InvariantCulture)));
		PaginateTypeSupport.RegisterValueParser(typeof(Mark), value => new Mark(value));
		PaginateTypeSupport.RegisterValueParser(typeof(Tally), value => new Tally { Count = int.Parse(value, CultureInfo.InvariantCulture) });
	}

	private async Task Selects(ShapeLeg leg, (string Field, string Criterion, int[] Ids) expected) { Assert.Equal(expected.Ids, await fixture.IdsAsync(leg, Config, Query.Filter(expected.Field, expected.Criterion))); }

	#region $contains over a collection

	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> ContainsCases => ValueShapeFixture.OnEveryLeg(
		("numbers", "$contains:2,3", [1, 3]),
		("numbers", "$contains:1,1", [1, 2]),
		("numbers", "$not:$contains:2,3", [2, 4]),
		("labels", "$contains:a", [1, 2]),
		("labels", "$contains:a,b", [1]),
		("labels", "$not:$contains:a", [3, 4]),
		("storedTimes", "$contains:12:00:00.5", [1, 3]),
		("storedMoments", "$contains:2026-08-02T10:00:00", [1, 2]),
		("storedMoments", "$contains:2026-08-02T10:00:00,2026-08-02T11:00:00", [1]),
		("storedMoments", "$not:$contains:2026-08-02T10:00:00", [3, 4]),
		("childNames", "$contains:ann", [1, 2]),
		("childNames", "$contains:ann,bob", [1]),
		("childNames", "$not:$contains:ann", [3, 4]),
		("childTimes", "$contains:10:30:00", [1, 2]),
		("childTimes", "$contains:10:30:00,12:00:00.5", [1]),
		("childTimes", "$not:$contains:10:30:00", [3, 4]),
		("childRecorded", "$contains:2026-08-02T10:00:00", [1, 2]),
		("childRecorded", "$contains:2026-08-02T10:00:00,2026-08-02T11:00:00", [1]),
		("childRecorded", "$not:$contains:2026-08-02T10:00:00", [3, 4]),
		("queriedTimes", "$contains:10:30:00", [1, 2]),
		("childWeights", "$contains:0.1", [1, 2]),
		("childWeights", "$contains:0.1,0.5", [1]),
		("childWeights", "$not:$contains:0.1", [3, 4]),
		("childRatios", "$contains:5.113937389975873e16", [1, 2]),
		("childSerials", "$contains:18446744073709551615", [1, 2]),
		("childSlots", "$contains:10:30:00", [1, 2]),
		("childSlots", "$contains:10:30:00,12:00:00.5", [1]),
		("childSlots", "$not:$contains:10:30:00", [3, 4]),
		("childMaybeSlots", "$contains:10:30:00", [1]),
		("childMaybeSlots", "$not:$contains:10:30:00", [2, 3, 4]),
		("childLoads", "$contains:0.1", [1, 2]),
		("childLoads", "$contains:0.1,0.5", [1]),
		("childLoads", "$not:$contains:0.1", [3, 4]),
		("childTallies", "$contains:1", [1, 2]),
		("childTallies", "$contains:1,2", [1]),
		("childTallies", "$not:$contains:1", [3, 4]),
		("childMarks", "$contains:x,y", [1]),
		("childMarks", "$contains:y", [1, 3])
	);

	[Theory]
	[MemberData(nameof(ContainsCases))]
	public Task Contains_requires_every_value_of_the_list(ShapeLeg leg, (string Field, string Criterion, int[] Ids) expected) { return Selects(leg, expected); }

	// Not on SQLite: a stored collection is JSON there, and EF Core writes a whole second into it as 10:30:00.0000000 but
	// sends the listed value as 10:30:00, so the two never compare equal.
	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> StoredWholeSecondCases => new(
		[ShapeLeg.Memory, ShapeLeg.PostgreSql],
		[
			("storedTimes", "$contains:10:30:00", [1, 2]),
			("storedTimes", "$contains:10:30:00,12:00:00.5", [1]),
			("storedTimes", "$not:$contains:10:30:00", [3, 4])
		]
	);

	[Theory]
	[MemberData(nameof(StoredWholeSecondCases))]
	public Task Contains_finds_a_whole_second_in_a_stored_collection(ShapeLeg leg, (string Field, string Criterion, int[] Ids) expected) { return Selects(leg, expected); }

	// Not in memory, where a list has no collation and $contains compares ordinally.
	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> CollationCases => ValueShapeFixture.OnEveryDatabase(
		("childCodes", "$contains:ABC", [1]),
		("childCodes", "$contains:ABC,Def", [1]),
		("childCodes", "$not:$contains:ABC", [2, 3, 4]),
		("distinctCodes", "$contains:ABC", [1])
	);

	[Theory]
	[MemberData(nameof(CollationCases))]
	public Task Contains_over_a_projection_follows_the_collation_of_the_column(ShapeLeg leg, (string Field, string Criterion, int[] Ids) expected) { return Selects(leg, expected); }

	private sealed class ShapeCodes {

		public int Id { get; init; }

		public IEnumerable<string> Codes { get; init; } = [];

	}

	/// <summary>The selector only names the collection here; the projection behind it is the caller's own.</summary>
	[Theory]
	[InlineData(ShapeLeg.Sqlite, "$contains:ABC", new[] { 1 })]
	[InlineData(ShapeLeg.Sqlite, "$not:$contains:ABC", new[] { 2, 3, 4 })]
	[InlineData(ShapeLeg.PostgreSql, "$contains:ABC", new[] { 1 })]
	[InlineData(ShapeLeg.PostgreSql, "$not:$contains:ABC", new[] { 2, 3, 4 })]
	public async Task Contains_over_a_member_of_the_callers_projection_follows_the_collation_too(ShapeLeg leg, string criterion, int[] ids) {

		var config = PaginateConfig<ShapeCodes>.Create(b => b
			.WithLimits(50, 50)
			.WithTieBreaker(d => d.Id)
			.Filterable("codes", d => d.Codes, PaginateFilterOperator.Contains)
		);

		await using var context = fixture.CreateContext(leg);
		var projected = context.Shapes.Select(s => new ShapeCodes { Id = s.Id, Codes = s.Children.Select(c => c.Code) });
		var matched = projected.ApplyPaginateFilters(Query.Filter("codes", criterion), config).Query;

		Assert.Equal(ids, await matched.Select(d => d.Id).Order().ToArrayAsync(TestContext.Current.CancellationToken));

	}

	/// <summary>
	///     Lists of 900 values. Every different value is a condition of its own, and SQLite counts each as one of the
	///     1,000 levels it accepts in a statement, so this is close to the longest list every leg answers.
	/// </summary>
	[Theory]
	[MemberData(nameof(LongLists))]
	public Task Contains_takes_a_list_of_900_values(ShapeLeg leg, (string Field, string Criterion, int[] Ids) expected) { return Selects(leg, expected); }

	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> LongLists {
		get {

			string numbers = string.Join(',', Enumerable.Range(1, 900));
			string times = string.Join(',', Enumerable.Range(1, 900).Select(second => TimeOnly.MinValue.Add(TimeSpan.FromSeconds(second)).ToString("HH:mm:ss")));

			return ValueShapeFixture.OnEveryLeg(
				("numbers", "$contains:" + numbers, []),
				("numbers", "$not:$contains:" + numbers, [1, 2, 3, 4]),
				("numbers", "$contains:" + string.Join(',', Enumerable.Repeat("2,3", 450)), [1, 3]),
				("childTimes", "$not:$contains:" + times, [1, 2, 3, 4]),
				("childNames", "$not:$contains:" + numbers, [1, 2, 3, 4]),
				("childNames", "$contains:" + string.Join(',', Enumerable.Repeat("ann,bob", 450)), [1])
			);

		}
	}

	[Theory]
	[InlineData(ShapeLeg.Sqlite, "numbers", "2,3", "@p IN (", "AND @p1 IN (")]
	[InlineData(ShapeLeg.Sqlite, "childNames", "ann,bob", "@p IN (", "AND @p1 IN (")]
	[InlineData(ShapeLeg.PostgreSql, "numbers", "2,3", "@p = ANY (", "AND @p1 = ANY (")]
	[InlineData(ShapeLeg.PostgreSql, "childNames", "ann,bob", "@p IN (", "AND @p1 IN (")]
	public void Contains_sends_each_value_as_a_condition_with_a_parameter_of_its_own(ShapeLeg leg, string field, string values, string first, string second) {
		string sql = fixture.Statement(leg, Config, Query.Filter(field, "$contains:" + values));

		Assert.Contains(first, sql, StringComparison.Ordinal);
		Assert.Contains(second, sql, StringComparison.Ordinal);
		Assert.Equal(2, sql.Count(character => character == '@'));
	}

	[Theory]
	[InlineData("numbers", "2,3,2,2")]
	[InlineData("numbers", "2,02,+2,3")]
	[InlineData("childNames", "ann,bob,ann")]
	[InlineData("childTimes", "10:30:00,10:30,12:00:00.5")]
	public void Contains_sends_a_repeated_value_once(string field, string values) {
		string sql = fixture.Statement(ShapeLeg.Sqlite, Config, Query.Filter(field, "$contains:" + values));

		Assert.Equal(2, sql.Count(character => character == '@'));
	}

	/// <summary>SQLite keeps a decimal as text, so <c>1.0</c> and <c>1.00</c> are equal in .NET and two values there.</summary>
	[Theory]
	[InlineData("amounts", "1.0,1.00")]
	[InlineData("names", "ann,Ann")]
	public void Contains_keeps_values_a_database_can_tell_apart(string field, string values) {
		var config = PaginateConfig<ValueShape>.Create(b => b
			.WithLimits(50, 50)
			.WithTieBreaker(s => s.Id)
			.Filterable("amounts", s => s.Children.Select(c => (decimal)c.Id), PaginateFilterOperator.Contains)
			.Filterable("names", s => s.Children.Select(c => c.Name), PaginateFilterOperator.Contains)
		);

		string sql = fixture.Statement(ShapeLeg.Sqlite, config, Query.Filter(field, "$contains:" + values));

		Assert.Equal(2, sql.Count(character => character == '@'));
	}

	private sealed record Marked(int Id, List<Mark> Marks);

	// In memory == on such a class compares references, so no parsed value would ever be found.
	[Fact]
	public void Contains_over_a_list_in_memory_matches_by_equals() {
		var config = PaginateConfig<Marked>.Create(b => b
			.WithLimits(50, 50)
			.WithTieBreaker(m => m.Id)
			.Filterable("marks", m => m.Marks, PaginateFilterOperator.Contains)
		);
		List<Marked> rows = [new(1, [new Mark("a")]), new(2, [new Mark("b")])];

		var matched = rows.AsQueryable().ApplyPaginateFilters(Query.Filter("marks", "$contains:a"), config).Query;

		Assert.Equal([1], matched.Select(m => m.Id));
	}

	#endregion

	#region $not over an element

	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> NullElementCases => ValueShapeFixture.OnEveryLeg(
		("childNick", "$eq:ann", [1, 2]),
		// The second child of row 1 and the child of row 3 have no nick, which counts as "not ann".
		("childNick", "$not:$eq:ann", [1, 3])
	);

	[Theory]
	[MemberData(nameof(NullElementCases))]
	public Task A_null_element_matches_the_negation(ShapeLeg leg, (string Field, string Criterion, int[] Ids) expected) { return Selects(leg, expected); }

	#endregion

	#region Values SQLite writes in two ways

	public static MatrixTheoryData<ShapeLeg, string, (string Field, string Values, int[] Ids)> EqualityCases => new(
		[ShapeLeg.Memory, ShapeLeg.Sqlite, ShapeLeg.PostgreSql],
		["$eq", "$in"],
		[
			("at", "10:30:00", [1]),
			("maybeAt", "10:30:00", [1, 3]),
			("liftedAt", "10:30:00", [1]),
			("length", "01:00:00", [1]),
			("length", "01:30:00.25", [2]),
			("childTime", "10:30:00", [1, 2]),
			("childWeight", "0.1", [1, 2]),
			("childRatio", "5.113937389975873e16", [1, 2]),
			("childSerial", "18446744073709551615", [1, 2]),
			("projectedTime", "10:30:00", [1, 2]),
			("storedTime", "10:30:00", [1, 2]),
			("storedTime", "12:00:00.5", [1, 3]),
			("storedWeight", "0.1", [1, 2]),
			("maybeStoredTime", "10:30:00", [1]),
			("castStoredTime", "10:30:00", [1]),
			("liftedStoredTime", "10:30:00", [1, 2]),
			("latestStoredTime", "10:30:00", [2]),
			("noteTime", "10:30:00", [1]),
			("noteWeight", "0.1", [1])
		]
	);

	/// <summary>
	///     SQLite holds a <see cref="TimeOnly" /> on a whole second as <c>10:30:00</c> in a column and as
	///     <c>10:30:00.0000000</c> in JSON, which a stored collection, an owned document, and the list <c>$in</c> sends
	///     all are. A <see cref="TimeSpan" /> of one hour is <c>01:00:00</c> and <c>1:00:00</c>, and each number here is
	///     read out of JSON as another one.
	/// </summary>
	[Theory]
	[MemberData(nameof(EqualityCases))]
	public Task A_value_is_found_whichever_way_the_provider_writes_it(ShapeLeg leg, string token, (string Field, string Values, int[] Ids) expected) {
		return Selects(leg, (expected.Field, $"{token}:{expected.Values}", expected.Ids));
	}

	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> ListCases => ValueShapeFixture.OnEveryLegButEfInMemory(
		("at", "$in:10:30:00,12:00:00.5", [1, 2]),
		("at", "$not:$in:10:30:00", [2, 3, 4]),
		("at", "$not:$eq:10:30:00", [2, 3, 4]),
		("maybeAt", "$in:10:30:00,12:00:00.5", [1, 2, 3]),
		("maybeAt", "$not:$in:10:30:00", [2, 4]),
		("maybeAt", "$not:$eq:10:30:00", [2, 4]),
		("length", "$in:01:00:00,02:00:00", [1, 3]),
		("length", "$not:$in:01:00:00,01:30:00.25", [3, 4]),
		("childTime", "$in:10:30:00,12:00:00.5", [1, 2, 3]),
		("childTime", "$not:$in:10:30:00", [1, 3]),
		("childWeight", "$in:0.1,2", [1, 2, 3]),
		("childWeight", "$not:$in:0.1", [1, 3]),
		("storedTime", "$not:$eq:10:30:00", [1, 3]),
		("storedTime", "$not:$in:10:30:00", [1, 3])
	);

	[Theory]
	[MemberData(nameof(ListCases))]
	public Task A_list_and_a_negation_find_the_same_values(ShapeLeg leg, (string Field, string Criterion, int[] Ids) expected) { return Selects(leg, expected); }

	/// <summary>The element of the query is the time itself here, as it is over a stored collection, and this one is a column.</summary>
	[Theory]
	[InlineData("$eq:10:30:00")]
	[InlineData("$in:10:30:00,11:00:00")]
	public async Task A_query_of_times_finds_a_whole_second(string criterion) {
		var config = PaginateConfig<TimeOnly>.Create(b => b.WithLimits(50, 50).WithTieBreaker(t => t).Filterable("time", t => t, PaginateFilterOperator.Eq, PaginateFilterOperator.In));
		await using var context = fixture.CreateContext(ShapeLeg.Sqlite);
		var times = context.Set<ValueShapeChild>().Select(c => c.Time).ApplyPaginateFilters(Query.Filter("time", criterion), config).Query;

		Assert.Equal([new TimeOnly(10, 30), new TimeOnly(10, 30)], await times.ToArrayAsync(TestContext.Current.CancellationToken));
	}

	[Theory]
	[InlineData(ShapeLeg.Sqlite, "$eq:10:30:00", "\"At\" = @p OR \"s\".\"At\" IN (\n    SELECT")]
	[InlineData(ShapeLeg.Sqlite, "$in:10:30:00,12:00:00.5", "\"At\" IN (@p, @p1) OR \"s\".\"At\" IN (\n    SELECT")]
	[InlineData(ShapeLeg.PostgreSql, "$eq:10:30:00", "WHERE s.\"At\" = @p\n")]
	[InlineData(ShapeLeg.PostgreSql, "$in:10:30:00,12:00:00.5", "WHERE s.\"At\" = ANY (@p)\n")]
	public void Both_forms_are_sent_on_sqlite_only(ShapeLeg leg, string criterion, string expected) {
		Assert.Contains(expected, fixture.Statement(leg, Config, Query.Filter("at", criterion)) + "\n", StringComparison.Ordinal);
	}

	#endregion

	#region A class without ==

	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> MarkCases => ValueShapeFixture.OnEveryLeg(
		("mark", "$eq:a", [1]),
		("mark", "$not:$eq:a", [2, 3, 4]),
		("mark", "$in:a,b", [1, 2])
	);

	// In memory == on such a class compares references, and rows 3 and 4 hold null.
	[Theory]
	[MemberData(nameof(MarkCases))]
	public Task A_class_without_an_equality_operator_is_compared_by_equals(ShapeLeg leg, (string Field, string Criterion, int[] Ids) expected) { return Selects(leg, expected); }

	#endregion

	#region OffsetDateTime on a database

	// Not in memory: NodaTime's equality compares local time and offset there, see NodaTimeTests.
	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> OffsetCases => ValueShapeFixture.OnEveryDatabase(
		("planned", "$eq:2026-08-02T10:00:00+02:00", [1]),
		("planned", "$eq:2026-08-02T08:00:00Z", [1]),
		("planned", "$eq:2026-08-02T03:00:00-05:00", [1]),
		("planned", "$in:2026-08-02T10:00:00+02:00,2026-08-02T04:00:00-05:00", [1, 2]),
		("planned", "$in:2026-08-02T08:00:00Z", [1]),
		("planned", "$not:$eq:2026-08-02T10:00:00+02:00", [2, 3, 4]),
		("maybePlanned", "$eq:2026-08-02T10:00:00+02:00", [1, 2]),
		("maybePlanned", "$eq:2026-08-02T08:00:00Z", [1, 2]),
		("maybePlanned", "$eq:2026-08-02T03:00:00-05:00", [1, 2]),
		("maybePlanned", "$in:2026-08-02T10:00:00+02:00,2026-08-02T04:00:00-05:00", [1, 2, 3])
	);

	[Theory]
	[MemberData(nameof(OffsetCases))]
	public Task An_offset_date_time_is_compared_as_the_same_instant(ShapeLeg leg, (string Field, string Criterion, int[] Ids) expected) { return Selects(leg, expected); }

	/// <summary>Both parse and have no form at offset zero: the calendar ends before the shifted local time.</summary>
	[Theory]
	[InlineData(ShapeLeg.Sqlite, "$eq:9999-12-31T23:00:00-05:00")]
	[InlineData(ShapeLeg.Sqlite, "$in:-9998-01-01T01:00:00+05:00")]
	[InlineData(ShapeLeg.PostgreSql, "$eq:-9998-01-01T01:00:00+05:00")]
	[InlineData(ShapeLeg.PostgreSql, "$in:9999-12-31T23:00:00-05:00")]
	public async Task An_offset_date_time_with_no_utc_form_is_a_400(ShapeLeg leg, string criterion) {
		var exception = await Assert.ThrowsAsync<PaginateQueryException>(() => fixture.IdsAsync(leg, Config, Query.Filter("planned", criterion)));

		Assert.Equal(PaginateQueryError.ValueInvalid, exception.Code);
		Assert.IsType<OverflowException>(exception.InnerException);
	}

	#endregion

	#region DateTime over both PostgreSQL column types

	public static MatrixTheoryData<ShapeLeg, string, (string Criterion, int[] Ids)> DateTimeCases => new(
		Enum.GetValues<ShapeLeg>(),
		["recorded", "zoned"],
		[
			("$eq:2026-08-02T10:00:00", [1]),
			("$eq:2026-08-02T10:00:00Z", [1]),
			("$eq:2026-08-02T12:00:00+02:00", [1]),
			("$in:2026-08-02T10:00:00,2026-08-02T13:00:00+02:00", [1, 2]),
			("$btw:2026-08-02T12:30:00+02:00,2026-08-02T12:00:00", [2, 3]),
			("$gte:2026-08-02T11:00:00", [2, 3]),
			("$gte:2026-08-02T13:00:00+02:00", [2, 3])
		]
	);

	[Theory]
	[MemberData(nameof(DateTimeCases))]
	public Task A_utc_column_is_compared_in_utc_with_or_without_a_zone(ShapeLeg leg, string field, (string Criterion, int[] Ids) expected) { return Selects(leg, (field, expected.Criterion, expected.Ids)); }

	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> NullableDateTimeCases => ValueShapeFixture.OnEveryLeg(
		("maybeRecorded", "$eq:2026-08-02T10:00:00", [1, 2]),
		("maybeRecorded", "$eq:2026-08-02T12:00:00+02:00", [1, 2]),
		("maybeRecorded", "$in:2026-08-02T10:00:00,2026-08-02T13:00:00+02:00", [1, 2, 3]),
		("maybeRecorded", "$btw:2026-08-02T12:30:00+02:00,2026-08-02T12:00:00", [3]),
		("maybeRecorded", "$gte:2026-08-02T13:00:00+02:00", [3]),
		("maybeRecorded", "$null", [4])
	);

	[Theory]
	[MemberData(nameof(NullableDateTimeCases))]
	public Task A_nullable_utc_column_is_compared_the_same_way(ShapeLeg leg, (string Field, string Criterion, int[] Ids) expected) { return Selects(leg, expected); }

	#endregion

	#region Which form a parsed value takes

	[Fact]
	public void Only_an_entity_root_without_a_relational_model_counts_as_non_relational() {

		using var inMemory = fixture.CreateContext(ShapeLeg.EfInMemory);
		using var sqlite = fixture.CreateContext(ShapeLeg.Sqlite);

		Assert.True(PaginateQueryableExtensions.IsNonRelational(inMemory.Shapes.Where(s => s.Id > 0).OrderBy(s => s.Id).Expression));
		Assert.False(PaginateQueryableExtensions.IsNonRelational(sqlite.Shapes.Where(s => s.Id > 0).OrderBy(s => s.Id).Expression));
		Assert.False(PaginateQueryableExtensions.IsNonRelational(new List<int>().AsQueryable().Expression));

	}

	/// <summary>
	///     The database form is offset zero, for a provider that refuses any other. A provider that compares with
	///     NodaTime's own equality needs the offset the caller sent.
	/// </summary>
	[Theory]
	[InlineData(false, "2026-08-02T08:00:00Z")]
	[InlineData(true, "2026-08-02T10:00:00+02")]
	public void An_offset_date_time_is_moved_to_offset_zero_for_a_relational_provider_only(bool nonRelational, string value) {

		var field = new PaginateScalarFilterField<ValueShape, OffsetDateTime>("planned", s => s.Planned, typeof(OffsetDateTime), new HashSet<PaginateFilterOperator> { PaginateFilterOperator.Eq });

		var predicate = field.BuildExpression(
			Expression.Parameter(typeof(ValueShape), "s"),
			new PaginateFilterCriterion(PaginateFilterOperator.Eq, "2026-08-02T10:00:00+02:00", false, PaginateFilterConnector.And),
			new PaginateExpressionContext(true, false, PaginateLikeDefaults.Strategy, 1, 256, nonRelational),
			20
		);

		Assert.Contains(value, predicate.ToString(), StringComparison.Ordinal);

	}

	/// <summary>The offset is part of the value there, as it is in a list, so the same moment written at another one is not found.</summary>
	[Theory]
	[InlineData("$eq:2026-08-02T08:00:00Z", new[] { 1 })]
	[InlineData("$eq:2026-08-02T10:00:00+02:00", new int[0])]
	[InlineData("$in:2026-08-02T08:00:00Z,2026-08-02T11:00:00+02:00", new[] { 1 })]
	public Task An_offset_date_time_keeps_its_offset_on_a_provider_that_is_not_relational(string criterion, int[] ids) { return Selects(ShapeLeg.EfInMemory, ("planned", criterion, ids)); }

	#endregion

}
