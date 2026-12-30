using Janzen.Pagination.PostgreSql;

// Declared in the core DI namespace so `p.UsePostgreSql()` is discoverable wherever AddPagination / AddAspNetCore
// are in scope, without an extra using directive.
namespace Janzen.Pagination.EntityFrameworkCore.DependencyInjection;

/// <summary>PostgreSQL opt-in for the <c>AddPagination</c> builder: <see cref="UsePostgreSql" />.</summary>
public static class PaginationBuilderPostgreSqlExtensions {

	/// <summary>
	///     Registers PostgreSQL's native <c>ILIKE</c> as the global pattern-match strategy for all pagination
	///     queries (case-insensitive search and pattern filtering). Call once inside <c>AddPagination(...)</c>. To ignore
	///     diacritics as well, call <c>UseLikeStrategy(NpgsqlLikeStrategies.Unaccent)</c> instead.
	/// </summary>
	public static IPaginationBuilder UsePostgreSql(this IPaginationBuilder builder) {
		ArgumentNullException.ThrowIfNull(builder);

		return builder.UseLikeStrategy(NpgsqlLikeStrategies.ILike);
	}

}
