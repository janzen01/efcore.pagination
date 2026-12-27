using Janzen.Pagination.NodaTime;

using System.Diagnostics.CodeAnalysis;

namespace Janzen.Pagination.EntityFrameworkCore.DependencyInjection;

/// <summary>NodaTime opt-in for the <c>AddPagination</c> builder: <see cref="UseNodaTime" />.</summary>
public static class PaginationBuilderNodaTimeExtensions {

	/// <summary>
	///     Registers support for the NodaTime types with the pagination engine; <see cref="PaginateNodaTime" /> lists
	///     them. Call inside the <c>AddPagination(...)</c> callback: <c>services.AddPagination(p =&gt; p.UseNodaTime())</c>.
	/// </summary>
	[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
	public static IPaginationBuilder UseNodaTime(this IPaginationBuilder builder) {
		ArgumentNullException.ThrowIfNull(builder);

		PaginateNodaTime.Register();
		return builder;
	}

}
