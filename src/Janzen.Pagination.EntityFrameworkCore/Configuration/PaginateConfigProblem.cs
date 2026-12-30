namespace Janzen.Pagination.EntityFrameworkCore.Configuration;

/// <summary>One thing <see cref="PaginateConfig{TEntity}.FindProblems" /> found wrong with a configuration.</summary>
/// <param name="Field">The name of the declared field, or <see langword="null" /> for the tie-breaker, which has none.</param>
/// <param name="Kind">What is wrong, for a test that leaves one kind out.</param>
/// <param name="Message">
///     The declaration and the reason in words, for a reader of the test output. It can quote the query and the model, so
///     it is not a text for an API client.
/// </param>
public sealed record PaginateConfigProblem(string? Field, PaginateConfigProblemKind Kind, string Message);

/// <summary>The kinds of problems <see cref="PaginateConfig{TEntity}.FindProblems" /> reports.</summary>
public enum PaginateConfigProblemKind {

	/// <summary>The database provider cannot translate the field, so every request that uses it fails with an exception.</summary>
	NotTranslatable = 0,

	/// <summary>Every request that uses the field is answered with a 400, e.g., because nothing can read a value of its type.</summary>
	AlwaysRejected = 1,

	/// <summary>No key and no unique index covers the tie-breaker, so a row can show up on two pages and another on none.</summary>
	TieBreakerNotUnique = 2,

	/// <summary>A range over an enum the database stores as text, which it compares alphabetically and not by the enum's values.</summary>
	TextOrderedEnum = 3,

	/// <summary>The same name is declared more than once for the same purpose. The last declaration is used, which can be intended.</summary>
	DuplicateField = 4,

	/// <summary>No sample value fits the field's type, so whether the database can translate the field is not known.</summary>
	NotChecked = 5

}
