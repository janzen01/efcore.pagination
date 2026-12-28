using Janzen.Pagination.EntityFrameworkCore.Engine;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.SqlServer.Storage.Internal;
using Microsoft.EntityFrameworkCore.Storage;

using System.Text;

namespace Janzen.Pagination.Tests;

/// <summary>
///     The characters SQL Server's code pages turn into a live wildcard after the engine escaped the value. No SQL
///     Server runs here: the character list is checked against .NET's own code page tables, and the provider
///     check against a SQLite context that carries the SQL Server provider's name. Nothing opens a connection.
/// </summary>
public sealed class SqlServerPatternTests {

	private sealed record UnmappedRow(int Id, string Name);

	private sealed class OwnTypeMappingSource(
		TypeMappingSourceDependencies dependencies,
		RelationalTypeMappingSourceDependencies relationalDependencies
	) : NamedSqlServerTypeMappingSource(dependencies, relationalDependencies);

	private static TestDbContext CreateContext(bool sqlServer) {

		var builder = new DbContextOptionsBuilder<TestDbContext>().UseSqlite();
		if (sqlServer) builder.ReplaceService<IRelationalTypeMappingSource, NamedSqlServerTypeMappingSource>();

		return new TestDbContext(builder.Options);

	}

	private static string Sql(bool sqlServer, PaginateQuery request) {
		using var context = CreateContext(sqlServer);
		return context.Products.Where(p => p.Id > 0).ApplyPaginateFilters(request, TestData.Config).Query.ToQueryString();
	}

	[Theory]
	[InlineData("$ilike:Þór", @"'%\Þór%'", "'%Þór%'")]
	[InlineData("$contains:Þór", @"'%\Þór%'", "'%Þór%'")]
	[InlineData("$sw:\uFF05x", "'\\\uFF05x%'", "'\uFF05x%'")]
	[InlineData("$sw:\u02C9\u02C9x", "'\\\u02C9\\\u02C9x%'", "'\u02C9\u02C9x%'")]
	public void A_filter_pattern_escapes_the_lookalikes_on_sql_server_only(string criterion, string sqlServer, string elsewhere) {
		Assert.Contains(sqlServer, Sql(true, Query.Filter("name", criterion)), StringComparison.Ordinal);
		Assert.Contains(elsewhere, Sql(false, Query.Filter("name", criterion)), StringComparison.Ordinal);
	}

	[Fact]
	public void A_search_pattern_escapes_the_lookalikes_on_sql_server_only() {
		Assert.Contains(@"'%\Þór%'", Sql(true, Query.Search("Þór")), StringComparison.Ordinal);
		Assert.Contains("'%Þór%'", Sql(false, Query.Search("Þór")), StringComparison.Ordinal);
	}

	/// <summary>The class a consumer derived from the provider's own lives in the consumer's namespace.</summary>
	[Fact]
	public void A_type_mapping_source_derived_from_the_providers_own_is_recognized() {
		using var context = new TestDbContext(new DbContextOptionsBuilder<TestDbContext>().UseSqlite().ReplaceService<IRelationalTypeMappingSource, OwnTypeMappingSource>().Options);

		Assert.True(PaginateQueryableExtensions.MayBe("SqlServer", context.Products.AsQueryable().Expression));
	}

	/// <summary>Raw SQL that returns a scalar has no entity type behind it, so nothing in the query names its provider.</summary>
	[Fact]
	public void A_query_whose_provider_cannot_be_told_counts_as_sql_server() {
		using var context = CreateContext(false);

		Assert.True(PaginateQueryableExtensions.MayBe("SqlServer", context.Database.SqlQuery<string>($"SELECT 'a' AS Value").Expression));
		Assert.False(PaginateQueryableExtensions.MayBe("SqlServer", context.Database.SqlQuery<UnmappedRow>($"SELECT 1 AS Id, 'a' AS Name").Expression));
		Assert.False(PaginateQueryableExtensions.MayBe("SqlServer", context.Products.AsQueryable().Expression));
	}

	[Fact]
	public void The_escaped_characters_are_exactly_the_ones_the_code_pages_turn_into_a_wildcard() {

		// Every code page a SQL Server collation uses, UTF-8 aside. A pattern is converted twice when the column's
		// differs from the database's, so each character is followed through every ordered pair of them.
		int[] codePages = [437, 850, 874, 932, 936, 949, 950, 1250, 1251, 1252, 1253, 1254, 1255, 1256, 1257, 1258];

		var characters = Enumerable.Range(0x80, 0x10000 - 0x80).Select(code => (char)code).Where(character => !char.IsSurrogate(character)).ToArray();
		var narrowed = codePages.Select(codePage => {
			var encoding = CodePagesEncodingProvider.Instance.GetEncoding(codePage)!;
			return characters.ToDictionary(character => character, character => encoding.GetString(encoding.GetBytes([character]))[0]);
		}).ToArray();

		var expected = characters.Where(character => narrowed.Any(first => IsWildcard(first[character])
			|| narrowed.Any(second => second.TryGetValue(first[character], out char result) && IsWildcard(result))));

		var escaped = characters.Where(character => PaginateExpressionUtils.EscapeLikePattern($"{character}") == $"\\{character}");

		Assert.Equal(expected.Select(Code), escaped.Select(Code));
		Assert.DoesNotContain(characters, character => PaginateExpressionUtils.EscapeLikePattern($"{character}", false) != $"{character}");

		static bool IsWildcard(char character) { return character is '\\' or '%' or '_' or '['; }
		static string Code(char character) { return $"U+{(int)character:X4}"; }

	}

}
