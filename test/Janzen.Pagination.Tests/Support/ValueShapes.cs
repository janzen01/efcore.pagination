using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

using Npgsql;

namespace Janzen.Pagination.Tests.Support;

/// <summary>A plain struct: no <c>op_Equality</c>, unlike the <c>record struct</c> the compiler writes one for.</summary>
public struct Grade {

	public int Points { get; set; }

}

/// <summary>
///     The value and collection shapes <see cref="Product" /> has no column for. The two times that carry a
///     fraction of a second and the many that do not are both load-bearing: EF Core's SQLite provider writes the
///     second kind differently into a column and into JSON. So are the numbers of the first child, each of which
///     SQLite reads out of JSON as something other than what the column holds.
/// </summary>
public sealed class ValueShape {

	public int Id { get; set; }

	public TimeOnly At { get; set; }

	public TimeOnly? MaybeAt { get; set; }

	public TimeSpan Length { get; set; }

	public List<TimeOnly> StoredTimes { get; set; } = [];

	public List<TimeOnly?> MaybeStoredTimes { get; set; } = [];

	public List<int> Numbers { get; set; } = [];

	public List<string>? Labels { get; set; }

	public Grade Grade { get; set; }

	public Grade? MaybeGrade { get; set; }

	public List<ValueShapeChild> Children { get; set; } = [];

}

public sealed class ValueShapeChild {

	public int Id { get; set; }

	public string Name { get; set; } = "";

	public TimeOnly Time { get; set; }

	public string? Nick { get; set; }

	public float Weight { get; set; }

	public double Ratio { get; set; }

	public ulong Serial { get; set; }

	public List<string> Marks { get; set; } = [];

}

public sealed class ValueShapeDbContext(DbContextOptions<ValueShapeDbContext> options) : DbContext(options) {

	public DbSet<ValueShape> Shapes => Set<ValueShape>();

	protected override void OnModelCreating(ModelBuilder modelBuilder) {
		var points = new ValueConverter<Grade, int>(grade => grade.Points, value => new Grade { Points = value });

		modelBuilder.Entity<ValueShape>().Property(shape => shape.Grade).HasConversion(points);
		modelBuilder.Entity<ValueShape>().Property(shape => shape.MaybeGrade).HasConversion(points);
	}

}

/// <summary>Where a request runs. The three have to answer alike.</summary>
public enum ShapeLeg {

	Memory,
	Sqlite,
	PostgreSql

}

/// <summary>
///     The same four rows in a list, in a SQLite in-memory database and, when
///     <see cref="PostgreSqlFixture.IsAvailable" />, on a PostgreSQL server. The server leg drops and recreates a
///     database of its own, named after the one the connection string names, so it never meets the other fixture's.
/// </summary>
public sealed class ValueShapeFixture : IAsyncLifetime {

	private SqliteConnection _connection = null!;
	private DbContextOptions<ValueShapeDbContext> _sqlite = null!;
	private DbContextOptions<ValueShapeDbContext>? _postgreSql;

	public async ValueTask InitializeAsync() {

		// The :memory: database lives as long as its connection, so the fixture owns one for its lifetime.
		_connection = new SqliteConnection("Filename=:memory:");
		await _connection.OpenAsync();

		_sqlite = new DbContextOptionsBuilder<ValueShapeDbContext>().UseSqlite(_connection).Options;
		await SeedAsync(_sqlite);

		if (!PostgreSqlFixture.IsAvailable) return;

		var target = new NpgsqlConnectionStringBuilder(PostgreSqlFixture.ConnectionString);
		target.Database += "_shapes";

		_postgreSql = new DbContextOptionsBuilder<ValueShapeDbContext>().UseNpgsql(target.ConnectionString).Options;
		await SeedAsync(_postgreSql);

	}

	public async ValueTask DisposeAsync() { await _connection.DisposeAsync(); }

	private static async Task SeedAsync(DbContextOptions<ValueShapeDbContext> options) {
		await using var context = new ValueShapeDbContext(options);
		await context.Database.EnsureDeletedAsync();
		await context.Database.EnsureCreatedAsync();
		context.Shapes.AddRange(Rows());
		await context.SaveChangesAsync();
	}

	private static List<ValueShape> Rows() {

		var whole = new TimeOnly(10, 30);
		var fraction = new TimeOnly(12, 0, 0, 500);
		const double ratio = 5.113937389975873e16;

		return [
			new() {
				Id = 1, At = whole, MaybeAt = whole, Length = TimeSpan.FromHours(1), StoredTimes = [whole, fraction],
				MaybeStoredTimes = [whole],
				Numbers = [1, 2, 3], Labels = ["a", "b"], Grade = new Grade { Points = 10 }, MaybeGrade = new Grade { Points = 10 },
				Children = [
					new ValueShapeChild { Id = 1, Name = "ann", Nick = "ann", Time = whole, Weight = 0.1f, Ratio = ratio, Serial = ulong.MaxValue, Marks = ["x", "y"] },
					new ValueShapeChild { Id = 2, Name = "bob", Time = fraction, Weight = 0.5f, Marks = ["x"] }
				]
			},
			new() {
				Id = 2, At = fraction, MaybeAt = fraction, Length = TimeSpan.FromMilliseconds(5_400_250), StoredTimes = [whole],
				Numbers = [1], Labels = ["a"], Grade = new Grade { Points = 20 }, MaybeGrade = new Grade { Points = 20 },
				Children = [new ValueShapeChild { Id = 3, Name = "ann", Nick = "ann", Time = whole, Weight = 0.1f, Ratio = ratio, Serial = ulong.MaxValue }]
			},
			new() {
				Id = 3, At = new TimeOnly(23, 59, 59), MaybeAt = whole, Length = TimeSpan.FromHours(2), StoredTimes = [fraction],
				Numbers = [2, 3], Labels = [], Grade = new Grade { Points = 10 }, MaybeGrade = new Grade { Points = 20 },
				Children = [new ValueShapeChild { Id = 4, Name = "cid", Time = fraction, Weight = 2, Marks = ["y"] }]
			},
			// Everything that can be empty or null is.
			new() { Id = 4 }
		];

	}

	/// <summary>Theory rows that ask each case on each leg.</summary>
	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> OnEveryLeg(params (string, string, int[])[] cases) { return new MatrixTheoryData<ShapeLeg, (string, string, int[])>(Enum.GetValues<ShapeLeg>(), cases); }

	/// <summary>The ids the request selects on <paramref name="leg" />, in id order.</summary>
	public async Task<int[]> IdsAsync(ShapeLeg leg, PaginateConfig<ValueShape> config, PaginateQuery request) {

		if (leg == ShapeLeg.Memory) return [.. Rows().AsQueryable().ApplyPaginateFilters(request, config).Query.Select(shape => shape.Id).Order()];

		await using var context = CreateContext(leg);
		return await context.Shapes.ApplyPaginateFilters(request, config).Query.Select(shape => shape.Id).Order().ToArrayAsync(TestContext.Current.CancellationToken);

	}

	/// <summary>The composed statement on one of the two database legs, without the parameter listing in front of it.</summary>
	public string Statement(ShapeLeg leg, PaginateConfig<ValueShape> config, PaginateQuery request) {
		using var context = CreateContext(leg);
		string sql = context.Shapes.ApplyPaginateFilters(request, config).Query.ToQueryString();
		return sql[sql.IndexOf("SELECT", StringComparison.Ordinal)..];
	}

	private ValueShapeDbContext CreateContext(ShapeLeg leg) {
		if (leg == ShapeLeg.Sqlite) return new ValueShapeDbContext(_sqlite);

		Assert.SkipUnless(PostgreSqlFixture.IsAvailable, PostgreSqlLegTests.Gate);
		return new ValueShapeDbContext(_postgreSql!);
	}

}
