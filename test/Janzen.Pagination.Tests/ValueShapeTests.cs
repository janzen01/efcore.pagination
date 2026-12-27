using Janzen.Pagination.NodaTime;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace Janzen.Pagination.Tests;

/// <summary>
///     Filters over value and collection shapes, asked in memory, on SQLite, and on PostgreSQL, which have to give
///     one answer. Every case runs on each leg, unless its region says why not; the PostgreSQL one is skipped where
///     no server is configured.
/// </summary>
public sealed class ValueShapeTests(ValueShapeFixture fixture) : IClassFixture<ValueShapeFixture> {

	private readonly static PaginateConfig<ValueShape> Config = PaginateConfig<ValueShape>.Create(b => b
		.WithLimits(50, 50)
		.WithGuards(maxFilterValues: 1_500)
		.WithTieBreaker(s => s.Id)
		.Filterable("numbers", s => s.Numbers, PaginateFilterOperator.Contains)
		.Filterable("labels", s => s.Labels, PaginateFilterOperator.Contains)
		.Filterable("storedTimes", s => s.StoredTimes, PaginateFilterOperator.Contains)
		.Filterable("childNames", s => s.Children.Select(c => c.Name), PaginateFilterOperator.Contains)
		.Filterable("childTimes", s => s.Children.Select(c => c.Time), PaginateFilterOperator.Contains)
		// The same projection spelled through Queryable, which EF Core translates to the same SQL.
		.Filterable("queriedTimes", s => s.Children.AsQueryable().Select(c => c.Time), PaginateFilterOperator.Contains)
		.Filterable("childWeights", s => s.Children.Select(c => c.Weight), PaginateFilterOperator.Contains)
		.Filterable("childRatios", s => s.Children.Select(c => c.Ratio), PaginateFilterOperator.Contains)
		.Filterable("childSerials", s => s.Children.Select(c => c.Serial), PaginateFilterOperator.Contains)
		.FilterableMany("childNick", s => s.Children, c => c.Nick, PaginateFilterOperator.Eq)
		.FilterableMany("childMarks", s => s.Children, c => c.Marks, PaginateFilterOperator.Contains)
		.Filterable("at", s => s.At, PaginateFilterOperator.In)
		.Filterable("maybeAt", s => s.MaybeAt, PaginateFilterOperator.In)
		.Filterable("length", s => s.Length, PaginateFilterOperator.In)
		.FilterableMany("childTime", s => s.Children, c => c.Time, PaginateFilterOperator.In)
		.FilterableMany("storedTime", s => s.StoredTimes, time => time, PaginateFilterOperator.In)
		.FilterableMany("maybeStoredTime", s => s.MaybeStoredTimes, time => time!.Value, PaginateFilterOperator.In)
		.Filterable("planned", s => s.Planned, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.Filterable("maybePlanned", s => s.MaybePlanned, PaginateFilterOperator.Eq, PaginateFilterOperator.In)
		.Filterable("recorded", s => s.Recorded)
		.Filterable("maybeRecorded", s => s.MaybeRecorded)
		.Filterable("zoned", s => s.Zoned)
	);

	static ValueShapeTests() { PaginateNodaTime.Register(); }

	private async Task Selects(ShapeLeg leg, (string Field, string Criterion, int[] Ids) expected) { Assert.Equal(expected.Ids, await fixture.IdsAsync(leg, Config, Query.Filter(expected.Field, expected.Criterion))); }

	#region $contains over a collection

	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> ContainsCases => ValueShapeFixture.OnEveryLeg(
		("numbers", "$contains:2,3", [1, 3]),
		("numbers", "$contains:1,1", [1, 2]),
		("numbers", "$not:$contains:2,3", [2, 4]),
		("labels", "$contains:a", [1, 2]),
		("labels", "$contains:a,b", [1]),
		("labels", "$not:$contains:a", [3, 4]),
		("storedTimes", "$contains:10:30:00", [1, 2]),
		("storedTimes", "$contains:10:30:00,12:00:00.5", [1]),
		("storedTimes", "$not:$contains:10:30:00", [3, 4]),
		("childNames", "$contains:ann", [1, 2]),
		("childNames", "$contains:ann,bob", [1]),
		("childNames", "$not:$contains:ann", [3, 4]),
		("childTimes", "$contains:10:30:00", [1, 2]),
		("childTimes", "$contains:10:30:00,12:00:00.5", [1]),
		("childTimes", "$not:$contains:10:30:00", [3, 4]),
		("queriedTimes", "$contains:10:30:00", [1, 2]),
		("childWeights", "$contains:0.1", [1, 2]),
		("childWeights", "$contains:0.1,0.5", [1]),
		("childWeights", "$not:$contains:0.1", [3, 4]),
		("childRatios", "$contains:5.113937389975873e16", [1, 2]),
		("childSerials", "$contains:18446744073709551615", [1, 2]),
		("childMarks", "$contains:x,y", [1]),
		("childMarks", "$contains:y", [1, 3])
	);

	[Theory]
	[MemberData(nameof(ContainsCases))]
	public Task Contains_requires_every_value_of_the_list(ShapeLeg leg, (string Field, string Criterion, int[] Ids) expected) { return Selects(leg, expected); }

	/// <summary>
	///     Lists of 1,500 values. As one predicate per value the list was
	///     deeper than the 1,000 levels SQLite accepts, and the request failed instead of answering.
	/// </summary>
	[Theory]
	[MemberData(nameof(LongLists))]
	public Task Contains_takes_a_list_of_any_length(ShapeLeg leg, (string Field, string Criterion, int[] Ids) expected) { return Selects(leg, expected); }

	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> LongLists {
		get {
			string numbers = string.Join(',', Enumerable.Range(1, 1_500));
			string times = string.Join(',', Enumerable.Range(1, 1_500).Select(second => TimeOnly.MinValue.Add(TimeSpan.FromSeconds(second)).ToString("HH:mm:ss")));

			return ValueShapeFixture.OnEveryLeg(
				("numbers", "$contains:" + numbers, []),
				("numbers", "$not:$contains:" + numbers, [1, 2, 3, 4]),
				("numbers", "$contains:" + string.Join(',', Enumerable.Repeat("2,3", 750)), [1, 3]),
				("childTimes", "$not:$contains:" + times, [1, 2, 3, 4])
			);
		}
	}

	[Theory]
	[InlineData(ShapeLeg.Sqlite, "json_each(@")]
	[InlineData(ShapeLeg.PostgreSql, "<@ ")]
	public void Contains_sends_its_list_as_one_parameter(ShapeLeg leg, string expansion) {

		string three = Statement(3);

		Assert.Contains(expansion, three, StringComparison.Ordinal);
		Assert.Equal(three, Statement(30));
		Assert.Equal(three, Statement(100));

		string Statement(int count) { return fixture.Statement(leg, Config, Query.Filter("numbers", "$contains:" + string.Join(',', Enumerable.Range(1, count)))); }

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

	#region $in over times

	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> InCases => ValueShapeFixture.OnEveryLeg(
		("at", "$in:10:30:00", [1]),
		("at", "$in:10:30:00,12:00:00.5", [1, 2]),
		("at", "$not:$in:10:30:00", [2, 3, 4]),
		("maybeAt", "$in:10:30:00", [1, 3]),
		("maybeAt", "$in:10:30:00,12:00:00.5", [1, 2, 3]),
		("maybeAt", "$not:$in:10:30:00", [2, 4]),
		("length", "$in:01:00:00,02:00:00", [1, 3]),
		("length", "$in:01:30:00.25", [2]),
		("length", "$not:$in:01:00:00,01:30:00.25", [3, 4]),
		("childTime", "$in:10:30:00", [1, 2]),
		("childTime", "$in:10:30:00,12:00:00.5", [1, 2, 3]),
		("childTime", "$not:$in:10:30:00", [1, 3]),
		("storedTime", "$in:10:30:00", [1, 2]),
		("storedTime", "$in:12:00:00.5", [1, 3]),
		("maybeStoredTime", "$in:10:30:00", [1])
	);

	/// <summary>
	///     Whole seconds and fractions are both here because only the first kind ever failed: SQLite holds
	///     <c>10:30:00</c> in the column, and the list it was compared with held <c>10:30:00.0000000</c>.
	/// </summary>
	[Theory]
	[MemberData(nameof(InCases))]
	public Task In_finds_a_time_whichever_way_the_provider_writes_it(ShapeLeg leg, (string Field, string Criterion, int[] Ids) expected) { return Selects(leg, expected); }

	[Theory]
	[InlineData(ShapeLeg.Sqlite)]
	[InlineData(ShapeLeg.PostgreSql)]
	public void In_sends_each_time_as_a_parameter_of_its_own(ShapeLeg leg) {
		Assert.Contains("\"At\" IN (@p, @p1)", fixture.Statement(leg, Config, Query.Filter("at", "$in:10:30:00,12:00:00.5")), StringComparison.Ordinal);
	}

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

	// EF Core's in-memory provider is not referenced here; a model no provider initialized has the same shape, an entity
	// query root with no relational annotation.
	[Fact]
	public void Only_an_entity_root_without_a_relational_model_counts_as_non_relational() {

		var builder = new ModelBuilder();
		builder.Entity<ValueShapeChild>();
		var bare = new EntityQueryRootExpression(builder.FinalizeModel().FindEntityType(typeof(ValueShapeChild))!);

		using var context = fixture.CreateContext(ShapeLeg.Sqlite);

		Assert.True(PaginateQueryableExtensions.IsNonRelational(bare));
		Assert.False(PaginateQueryableExtensions.IsNonRelational(context.Shapes.Where(s => s.Id > 0).OrderBy(s => s.Id).Expression));
		Assert.False(PaginateQueryableExtensions.IsNonRelational(new List<int>().AsQueryable().Expression));

	}

	#endregion

}
