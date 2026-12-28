using Janzen.Pagination.EntityFrameworkCore.Model;

using System.Collections.Frozen;

namespace Janzen.Pagination.EntityFrameworkCore.Engine;

internal enum PaginateFilterConnector {

	And,
	Or

}

// Connector is null when the criterion carried no $and / $or token. The distinction is the whole point: a
// connector says how this criterion joins the one before it, so on a field's first criterion there is nothing
// for it to join to, and the engine rejects it rather than reading and discarding it.
internal sealed record PaginateFilterCriterion(
	PaginateFilterOperator Operator,
	string Value,
	bool Not,
	PaginateFilterConnector? Connector
);

internal static class PaginateFilterParser {

	public const string NotToken = "$not";
	public const string AndToken = "$and";
	public const string OrToken = "$or";

	private readonly static FrozenDictionary<string, PaginateFilterOperator> Operators = new Dictionary<string, PaginateFilterOperator>(StringComparer.OrdinalIgnoreCase) {
		["$eq"] = PaginateFilterOperator.Eq,
		["$in"] = PaginateFilterOperator.In,
		["$null"] = PaginateFilterOperator.Null,
		["$ilike"] = PaginateFilterOperator.ILike,
		["$sw"] = PaginateFilterOperator.StartsWith,
		["$contains"] = PaginateFilterOperator.Contains,
		["$lt"] = PaginateFilterOperator.LessThan,
		["$lte"] = PaginateFilterOperator.LessThanOrEqual,
		["$gt"] = PaginateFilterOperator.GreaterThan,
		["$gte"] = PaginateFilterOperator.GreaterThanOrEqual,
		["$btw"] = PaginateFilterOperator.Between
	}.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

	// Inverted from Operators at startup so the two directions cannot drift; two tokens accidentally mapped to the
	// same operator make ToFrozenDictionary throw at type initialization. (The reverse mistake — one token listed
	// twice in Operators — silently last-wins in the indexer initializer, so keep the token keys unique.)
	// Span lookup over the same frozen dictionary: the modifier walk below holds the rest of the value as a
	// ReadOnlySpan<char>, and StringComparer.OrdinalIgnoreCase is an IAlternateEqualityComparer, so the token
	// can be matched without materializing it. That is a constraint on Operators, not a free choice: give it a
	// comparer that is not an IAlternateEqualityComparer and this line throws from the type initializer, so the
	// first filtered request of the process dies with a TypeInitializationException naming neither the comparer
	// nor the edit. Keep the two together.
	private readonly static FrozenDictionary<string, PaginateFilterOperator>.AlternateLookup<ReadOnlySpan<char>> OperatorLookup =
		Operators.GetAlternateLookup<ReadOnlySpan<char>>();

	private readonly static FrozenDictionary<PaginateFilterOperator, string> OperatorTokens =
		Operators.ToFrozenDictionary(pair => pair.Value, pair => pair.Key);

	public static PaginateFilterCriterion Parse(string field, string raw) {

		if (string.IsNullOrWhiteSpace(raw)) throw new PaginateQueryException($"Filter '{field}' must not be empty.") { Code = PaginateQueryError.FilterCriterionMalformed };

		// Every filter value passes through here before an operator, a target type or a provider is chosen, which
		// is the only place one guard covers all of them: the pattern operators never reach PaginateValueConverter.
		PaginateInputGuard.RejectNul(raw, $"Filter '{field}'");

		// A span, not a string. Re-slicing a string per modifier copied the whole tail each time, so the walk
		// cost O(L^2) in the value's length: 1 600 repeated "$not:" prefixes -- one 8 KB request line, which is
		// Kestrel's default MaxRequestLineSize -- allocated 12.9 MB before any guard could see the value. Slicing
		// a span allocates nothing, and the two strings that are genuinely needed are materialized once, on the
		// terminal iteration. Do not "simplify" this back to string slicing.
		ReadOnlySpan<char> remaining = raw;
		bool not = false;
		PaginateFilterConnector? connector = null;

		while (TryReadToken(remaining, out var token, out var afterToken)) {

			if (token.Equals(NotToken, StringComparison.OrdinalIgnoreCase)) {
				not = true;
				remaining = afterToken;
				continue;
			}

			if (token.Equals(AndToken, StringComparison.OrdinalIgnoreCase)) {
				connector = PaginateFilterConnector.And;
				remaining = afterToken;
				continue;
			}

			if (token.Equals(OrToken, StringComparison.OrdinalIgnoreCase)) {
				connector = PaginateFilterConnector.Or;
				remaining = afterToken;
				continue;
			}

			if (!OperatorLookup.TryGetValue(token, out var filterOperator)) {
				throw new PaginateQueryException($"Filter '{field}' uses unknown operator '{PaginateInputGuard.Echo(token.ToString())}'.") { Code = PaginateQueryError.FilterOperatorUnknown };
			}

			// $null is documented as valueless, and PaginateFilterField drops whatever follows it, so `$null:false`
			// used to behave as a bare `$null` — the opposite of what the caller wrote. Reaching here at all means
			// a colon followed the token, so a bare `$null:` is refused on the same condition: tolerating it while
			// refusing `$null:false` was an inconsistency the library invented for itself.
			return filterOperator == PaginateFilterOperator.Null
				? throw new PaginateQueryException($"Filter '{field}' does not take a value for '$null'.") { Code = PaginateQueryError.FilterCriterionMalformed }
				: new PaginateFilterCriterion(filterOperator, afterToken.ToString(), not, connector);

		}

		if (OperatorLookup.TryGetValue(remaining, out var terminalOperator)) {
			return terminalOperator != PaginateFilterOperator.Null
				? throw new PaginateQueryException($"Filter '{field}' must use the format '$operator:value'.") { Code = PaginateQueryError.FilterCriterionMalformed }
				: new PaginateFilterCriterion(terminalOperator, string.Empty, not, connector);
		}

		throw new PaginateQueryException($"Filter '{field}' must use the format '$operator:value'.") { Code = PaginateQueryError.FilterCriterionMalformed };

	}

	public static string GetConnectorToken(PaginateFilterConnector connector) { return connector == PaginateFilterConnector.Or ? OrToken : AndToken; }

	public static string GetOperatorToken(PaginateFilterOperator filterOperator) {
		return OperatorTokens.TryGetValue(filterOperator, out string? token)
			? token
			: throw new ArgumentOutOfRangeException(nameof(filterOperator), filterOperator, null);
	}

	/// <summary>The operators that match a pattern on a string field, so the ones the search-length guards bound there.</summary>
	public static bool IsPatternOperator(PaginateFilterOperator filterOperator) {
		return filterOperator is PaginateFilterOperator.ILike or PaginateFilterOperator.StartsWith or PaginateFilterOperator.Contains;
	}

	private static bool TryReadToken(ReadOnlySpan<char> value, out ReadOnlySpan<char> token, out ReadOnlySpan<char> remaining) {

		int separator = value.IndexOf(':');

		if (separator <= 0) {
			token = default(ReadOnlySpan<char>);
			remaining = default(ReadOnlySpan<char>);
			return false;
		}

		token = value[..separator];
		remaining = value[(separator + 1)..];

		return true;

	}

}
