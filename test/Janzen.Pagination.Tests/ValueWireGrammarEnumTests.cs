using System.Text.Json;
using System.Text.Json.Serialization;

namespace Janzen.Pagination.Tests;

/// <summary>
///     The wire grammar for an enum filter value. Every case here is one <c>reference/query-string/</c> already
///     calls invalid — "by name only … Numeric values are rejected" — and the parser accepted anyway, because
///     the numeric guard reads the first character while <see cref="Enum.Parse(Type, string, bool)" /> trims and
///     splits on commas before it looks at anything.
/// </summary>
public sealed class ValueWireGrammarEnumTests {

	private static IQueryable<Product> Products() { return TestData.Products().AsQueryable(); }

	private static Task<PaginatedResponse<ProductDto>> Page(PaginateQuery request) {
		return Products().PageAsync<ProductDto>(request);
	}

	private static Task<string> Rejects(PaginateQuery request) {
		return Assertions.RejectsAsync(() => Products().PageAsync<ProductDto>(request));
	}

	/// <remarks>
	///     A bare <c>+</c> decodes to a space, so <c>?filter.status=$eq:+1</c> arrives here as <c>" 1"</c> — the
	///     shape the guard has to catch, and the one the existing <c>$eq:+1</c> case never exercised.
	/// </remarks>
	[Theory]
	[InlineData(" 1")]
	[InlineData(" +1")]
	[InlineData("  2")]
	[InlineData(" -1")]
	[InlineData("1 ")]
	public async Task An_enum_refuses_a_whitespace_padded_numeric_value(string value) {
		Assert.Equal($"Value '{value}' is not valid for 'status'.", await Rejects(Query.Filter("status", $"$eq:{value}")));
	}

	/// <remarks>
	///     <c>Enum.Parse</c> OR-combines a comma list arithmetically, so <c>$eq:Draft,Active</c> resolves to
	///     <c>0 | 1 = Active</c> and every Draft row disappears from a page the caller believes holds both.
	/// </remarks>
	[Theory]
	[InlineData("Draft,Active")]
	[InlineData("Draft, Active")]
	[InlineData("Active,Nope")]
	[InlineData("Draft,")]
	public async Task An_enum_refuses_a_comma_list_on_a_single_value_operator(string value) {
		Assert.Equal($"Value '{value}' is not valid for 'status'.", await Rejects(Query.Filter("status", $"$eq:{value}")));
	}

	[Fact]
	public async Task An_enum_list_is_still_expressed_with_the_in_operator() {
		Assertions.HasIds(await Page(Query.Filter("status", "$in:Draft,Active")), 1, 2, 3, 4, 5, 7, 8);
	}

	[Theory]
	[InlineData("Draft")]
	[InlineData("draft")]
	[InlineData(" Draft ")]
	public async Task An_enum_still_matches_a_declared_member_name(string value) {
		Assertions.HasIds(await Page(Query.Filter("status", $"$eq:{value}")), 3, 5);
	}

	/// <summary>One member per rule: a wire name, a digit first, and a wire name that is another member's C# name.</summary>
	public enum Phase {

		Draft,

		[JsonStringEnumMemberName("in_work")] InWork,

		[JsonStringEnumMemberName("3d_secure")] ThreeDSecure,

		[JsonStringEnumMemberName("closed")] Archived,

		Closed

	}

	public sealed record Job(int Id, Phase Phase, IReadOnlyList<Phase> History);

	public readonly static PaginateConfig<Job> Jobs = PaginateConfig<Job>.Create(b => b
		.WithLimits(defaultLimit: 20, maxLimit: 50)
		.WithTieBreaker(job => job.Id)
		.Filterable("phase", job => job.Phase)
		.FilterableMany("history", job => job.History, phase => phase, PaginateFilterOperator.Eq)
	);

	private static async Task<int[]> JobIds(string field, string criterion) {

		var jobs = Enum.GetValues<Phase>().Select(phase => new Job((int)phase, phase, [phase])).AsQueryable();
		var page = await jobs.PaginateMapAsync(Query.Filter(field, criterion), Jobs, job => job.Id, ct: TestContext.Current.CancellationToken);
		return [.. page.Items];

	}

	/// <summary>
	///     A filter takes the name a JSON response carries. The value a client reads in a row was a <c>400</c> when
	///     it was sent back, because the parser knew the C# names only.
	/// </summary>
	[Fact]
	public async Task Every_enum_value_a_response_carries_filters_for_itself() {

		var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };

		foreach (var phase in Enum.GetValues<Phase>()) {
			string sent = JsonSerializer.Deserialize<string>(JsonSerializer.Serialize(phase, options))!;
			Assert.Equal((int)phase, Assert.Single(await JobIds("phase", $"$eq:{sent}")));
		}

	}

	[Theory]
	[InlineData("in_work", Phase.InWork)]
	[InlineData("IN_WORK", Phase.InWork)]
	[InlineData(" in_work ", Phase.InWork)]
	[InlineData("InWork", Phase.InWork)]
	[InlineData("inwork", Phase.InWork)]
	[InlineData("3d_secure", Phase.ThreeDSecure)]
	// Where one member's wire name is another member's C# name in lower case, the exact spelling decides, as it
	// does in System.Text.Json.
	[InlineData("closed", Phase.Archived)]
	[InlineData("Closed", Phase.Closed)]
	public async Task An_enum_takes_its_wire_name_and_its_member_name(string value, Phase expected) {
		Assert.Equal((int)expected, Assert.Single(await JobIds("phase", $"$eq:{value}")));
		Assert.Equal((int)expected, Assert.Single(await JobIds("history", $"$eq:{value}")));
	}

	[Fact]
	public async Task An_enum_list_takes_both_spellings() {
		int[] ids = await JobIds("phase", "$in:Draft,in_work,ThreeDSecure");
		Assert.Equal([(int)Phase.Draft, (int)Phase.InWork, (int)Phase.ThreeDSecure], ids);
	}

}
