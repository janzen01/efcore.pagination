using Janzen.Pagination.EntityFrameworkCore.Configuration;
using Janzen.Pagination.EntityFrameworkCore.Model;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;

namespace Janzen.Pagination.EntityFrameworkCore.Engine;

/// <summary>
///     Puts every declared field through the same expression building a request goes through and asks EF Core for the SQL.
///     The fields come straight from the configuration rather than through a request, because a request cannot reach the
///     ones <c>When(false)</c> switched off.
/// </summary>
[RequiresUnreferencedCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
[RequiresDynamicCode(PaginateQueryableExtensions.AotIncompatibleMessage)]
internal sealed class PaginateConfigCheck<TEntity> {

	private const string SampleDate = "2000-01-01";

	// Tried in order until the field's own parser takes one. The moments go before the bare date, which a whole-day field
	// reads as something else and which is therefore tried on such a field separately.
	private readonly static string[] Samples = [
		"1", "true", "2000-01-01T00:00:00Z", "2000-01-01T00:00:00", SampleDate, "2000-01", "00:00:00", "PT1H",
		"01234567-89ab-cdef-0123-456789abcdef", "a", "a@example.com", "https://example.com", "127.0.0.1"
	];

	private readonly IQueryable<TEntity> _source;
	private readonly PaginateConfig<TEntity> _config;
	private readonly PaginateExpressionContext _context;
	private readonly IEntityType? _root;
	private readonly List<PaginateConfigProblem> _problems = [];

	public PaginateConfigCheck(IQueryable<TEntity> source, PaginateConfig<TEntity> config) {

		_source = source;
		_config = config;
		_context = PaginateQueryableExtensions.CreateContext(source, config);
		_root = PaginateQueryableExtensions.FindRoot(source.Expression)?.EntityType;

		// Over a list nothing is translated, so the check would find nothing and say that all is well.
		if (!_context.UseDatabaseFunctions) throw new ArgumentException("The check needs a query of an Entity Framework Core context; over any other source nothing is translated.", nameof(source));

		// A source that does not translate by itself would be reported once per field, so its own exception goes out instead.
		_ = source.ToQueryString();

	}

	public IReadOnlyList<PaginateConfigProblem> Run(
		IEnumerable<PaginateSortField> sortable,
		IEnumerable<PaginateSearchField<TEntity>> searchable,
		IEnumerable<PaginateFilterField> filterable
	) {

		CheckTieBreaker();
		foreach (var field in sortable.OrderBy(field => field.Name, StringComparer.Ordinal)) CheckSort(field);
		foreach (var field in searchable.OrderBy(field => field.Name, StringComparer.Ordinal)) CheckSearch(field);
		foreach (var field in filterable.OrderBy(field => field.Name, StringComparer.Ordinal)) CheckFilter(field);

		return _problems;

	}

	private void CheckTieBreaker() {

		var selector = _config.TieBreakerSelector!;

		if (Translate(() => PaginateQueryableExtensions.ApplySorts(_source, [(selector, false, PaginateNullOrder.ProviderDefault)])) is { } failure) {
			_problems.Add(new PaginateConfigProblem(null, failure.Kind, $"Tie-breaker: {failure.Message}"));
			return;
		}

		// Only what the model can answer for sure: a property of the entity itself, on an entity that has a key at all.
		if (selector.Body is not MemberExpression { Expression: ParameterExpression, Member.Name: var name }) return;
		if (_root?.FindPrimaryKey() is null || !typeof(TEntity).IsAssignableFrom(_root.ClrType)) return;
		if (_root.FindProperty(name) is not { } property) return;

		// A unique index lets any number of nulls through on most databases.
		bool unique = property.GetContainingKeys().Any(key => key.Properties.Count == 1)
			|| (!property.IsNullable && property.GetContainingIndexes().Any(index => index is { IsUnique: true, Properties.Count: 1 }));

		if (!unique) {
			_problems.Add(new PaginateConfigProblem(null, PaginateConfigProblemKind.TieBreakerNotUnique, $"Tie-breaker: the model has no key and no unique index over '{name}' alone, so two rows can share a value and swap places between pages."));
		}

	}

	private void CheckSort(PaginateSortField field) {

		var nulls = field.NullOrder ?? PaginateNullOrder.ProviderDefault;

		// Both directions in one query, because only one of them needs the extra key of a null order.
		if (Translate(() => PaginateQueryableExtensions.ApplySorts(_source, [(field.Selector, false, nulls), (field.Selector, true, nulls)])) is { } failure) {
			_problems.Add(new PaginateConfigProblem(field.Name, failure.Kind, $"Sort '{field.Name}': {failure.Message}"));
		}

	}

	private void CheckSearch(PaginateSearchField<TEntity> field) {

		if (CheckCondition(field.Type, SamplesOf(field.Type), Build) is { } failure) _problems.Add(new PaginateConfigProblem(field.Name, failure.Kind, $"Search '{field.Name}': {failure.Message}"));

		Expression? Build(ParameterExpression entity, string sample) => field.BuildExpression(entity, sample, PaginateExpressionUtils.BuildLikePattern(sample, false, _context), _context);

	}

	private void CheckFilter(PaginateFilterField field) {

		// One problem per kind rather than per operator: five ranges over one column fail for one reason.
		var failures = field.Operators.Order()
			.Select(filterOperator => (Token: PaginateFilterParser.GetOperatorToken(filterOperator), Failure: FindFailure(filterOperator)))
			.Where(result => result.Failure is not null)
			.GroupBy(result => result.Failure!.Kind);

		foreach (var failure in failures) {
			_problems.Add(new PaginateConfigProblem(field.Name, failure.Key, $"Filter '{field.Name}' with {string.Join(", ", failure.Select(result => result.Token))}: {failure.First().Failure!.Message}"));
		}

		Failure? FindFailure(PaginateFilterOperator filterOperator) {

			var valueType = filterOperator == PaginateFilterOperator.Contains && field.ElementType is { } elementType ? elementType : field.Type;
			var failure = CheckCondition(valueType, SamplesOf(valueType), Build);

			return failure is null && field.WholeDayZone is not null ? CheckCondition(valueType, [SampleDate], Build) : failure;

			Expression Build(ParameterExpression entity, string sample) {
				string value = filterOperator == PaginateFilterOperator.Between ? $"{sample},{sample}" : sample;
				return field.BuildExpression(entity, new PaginateFilterCriterion(filterOperator, value, false, null), _context, _config.MaxFilterValues);
			}

		}

	}

	/// <summary>Builds the condition with the first of <paramref name="samples" /> the field takes and translates it.</summary>
	private Failure? CheckCondition(Type valueType, IEnumerable<string> samples, Func<ParameterExpression, string, Expression?> build) {

		var entity = Expression.Parameter(typeof(TEntity), "item");

		foreach (string sample in samples) {

			Expression? condition;

			try {
				condition = build(entity, sample);
			} catch (PaginateQueryException exception) {
				if (exception.Code == PaginateQueryError.ValueInvalid) continue;

				return new Failure(PaginateConfigProblemKind.AlwaysRejected, exception.Message);
			}

			// A search field answers a term that is no value of its type with null.
			if (condition is null) continue;

			return Translate(() => _source.Where(Expression.Lambda<Func<TEntity, bool>>(condition, entity)))
				?? (ComparesTextOrderedEnum(condition) ? new Failure(PaginateConfigProblemKind.TextOrderedEnum, "the model stores the enum as text, so the database compares it alphabetically and not by the enum's values.") : null);

		}

		return new Failure(PaginateConfigProblemKind.NotChecked, $"none of the sample values is a '{(valueType.GetNullableUnderlyingType() ?? valueType).Name}'. Use the field in a test of its own.");

	}

	// ToQueryString compiles the query as far as its SQL and opens no connection. What a provider throws for an expression it
	// does not know is up to the provider.
	private static Failure? Translate(Func<IQueryable<TEntity>> compose) {
		try {
			_ = compose().ToQueryString();
			return null;
		} catch (Exception exception) when (exception is not OperationCanceledException) {
			return new Failure(PaginateConfigProblemKind.NotTranslatable, exception.Message);
		}
	}

	private IEnumerable<string> SamplesOf(Type valueType) {

		var type = valueType.GetNullableUnderlyingType() ?? valueType;

		if (type == typeof(string)) return [new string('a', _config.MinSearchLength)];

		return type.IsEnum ? PaginateValueConverter.GetEnumNames(type).Select(member => member.WireName) : Samples;

	}

	private bool ComparesTextOrderedEnum(Expression condition) {

		if (_root is null) return false;

		var visitor = new EnumRangeVisitor();
		_ = visitor.Visit(condition);

		return visitor.Members.Count > 0 && _root.Model.GetEntityTypes().SelectMany(type => type.GetFlattenedProperties()).Any(property =>
			property.FindTypeMapping()?.Converter?.ProviderClrType == typeof(string)
			&& visitor.Members.Any(member => property.PropertyInfo?.HasSameMetadataDefinitionAs(member) == true)
		);

	}

	private sealed record Failure(PaginateConfigProblemKind Kind, string Message);

	/// <summary>Collects the enum members a <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, or <c>&gt;=</c> compares.</summary>
	private sealed class EnumRangeVisitor : ExpressionVisitor {

		public List<MemberInfo> Members { get; } = [];

		protected override Expression VisitBinary(BinaryExpression node) {

			if (node.NodeType is ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual) {
				AddEnumMember(node.Left);
				AddEnumMember(node.Right);
			}

			return base.VisitBinary(node);

		}

		// The compiler and the engine both compare the underlying number, and a nullable goes through its Value first.
		private void AddEnumMember(Expression operand) {
			while (operand is UnaryExpression { NodeType: ExpressionType.Convert } convert) operand = convert.Operand;
			if (operand is MemberExpression { Member.Name: "Value", Expression: { } nullable } && nullable.Type.GetNullableUnderlyingType() is not null) operand = nullable;

			if (operand is MemberExpression member && (member.Type.GetNullableUnderlyingType() ?? member.Type).IsEnum) Members.Add(member.Member);
		}

	}

}
