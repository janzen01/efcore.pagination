using Janzen.Pagination.EntityFrameworkCore.Like;

namespace Janzen.Pagination.EntityFrameworkCore.Engine;

// Threaded through expression building: which leg is being composed for, which LIKE strategy, and the two
// search-length guards -- the pattern operators emit the same LIKE '%...%' the search term does, so the numbers
// that bound one have to reach the other, and the field builder has no access to the configuration.
//
// TWO leg flags, not one negated. UseDatabaseFunctions is "this is EF Core, emit EF.Parameter and EF.Functions";
// InMemory is "this is EnumerableQuery, emit the constructs LINQ-to-Objects needs and a database would refuse".
// They are not complements: a third-party provider that is neither — a synchronous LINQ provider over a
// database — answers false to both, and gets the plain translatable tree rather than either specialization.
// Reading `!UseDatabaseFunctions` as "in memory" is what handed such a provider string.Compare with a
// StringComparison and a null-safe rewrite it has no use for, on a path that previously worked.
//
// NonRelational narrows the first one, for a parsed value only: an EF Core provider with no relational column behind
// it (the in-memory one, which compares with the type's own equality) keeps the value's in-memory form.
//
// MayBeSqlServer widens what a pattern escapes, and MayBeSqlite adds the second form of a value SQLite writes in two
// ways. Both default to true because a query that does not name its provider counts as either.
internal readonly record struct PaginateExpressionContext(
	bool UseDatabaseFunctions,
	bool InMemory,
	IPaginateLikeStrategy LikeStrategy,
	int MinSearchLength,
	int MaxSearchLength,
	bool NonRelational = false,
	bool MayBeSqlServer = true,
	bool MayBeSqlite = true
);
