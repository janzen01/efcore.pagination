namespace Janzen.Pagination.Tests.Support;

public static class SqlText {

	/// <summary>
	///     The statement alone, with its whitespace collapsed. <c>ToQueryString</c> puts a <c>.param set</c> line per
	///     parameter in front, and dropping those is what makes "the value does not appear" mean the statement: the
	///     listing carries every value, parameterized or not.
	/// </summary>
	public static string Statement(string sql) {
		return string.Join(' ', sql
			.Split('\n')
			.Where(line => !line.TrimStart().StartsWith(".param", StringComparison.Ordinal))
			.SelectMany(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
		);
	}

}
