using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

using NodaTime;

using Npgsql;

namespace Janzen.Pagination.Tests.Support;

/// <summary>A plain struct: no <c>op_Equality</c>, unlike the <c>record struct</c> the compiler writes one for.</summary>
public struct Grade {

	public int Points { get; set; }

}

/// <summary>Another struct without <c>op_Equality</c>, for the parser <c>ValueShapeTests</c> registers.</summary>
public struct Tally {

	public int Count { get; set; }

}

/// <summary>A class that overrides <see cref="object.Equals(object)" /> and declares no <c>==</c>, as <see cref="System.Net.IPAddress" /> does.</summary>
public sealed class Mark(string text) {

	public string Text { get; } = text;

	public override bool Equals(object? obj) { return obj is Mark mark && mark.Text == Text; }

	public override int GetHashCode() { return Text.GetHashCode(StringComparison.Ordinal); }

}

/// <summary>A type of the application's own, kept in a column as the time inside it.</summary>
public readonly record struct Slot(TimeOnly Start);

/// <summary>The same around a <see cref="float" />.</summary>
public readonly record struct Load(float Kilograms);

/// <summary>
///     The value and collection shapes <see cref="Product" /> has no column for. The two times that carry a
///     fraction of a second and the many that do not are both load-bearing: EF Core's SQLite provider writes a
///     <see cref="TimeOnly" /> of the second kind differently into a column and into JSON. So are the numbers of the
///     first child, each of which SQLite reads out of JSON as something other than what the column holds.
/// </summary>
public sealed class ValueShape {

	public int Id { get; set; }

	public TimeOnly At { get; set; }

	public TimeOnly? MaybeAt { get; set; }

	public TimeSpan Length { get; set; }

	public List<TimeOnly> StoredTimes { get; set; } = [];

	public List<TimeOnly?> MaybeStoredTimes { get; set; } = [];

	public List<float> StoredWeights { get; set; } = [];

	/// <summary>Kept as one JSON document, so none of its values has a column.</summary>
	public ValueShapeNote? Note { get; set; }

	public List<int> Numbers { get; set; } = [];

	public List<string>? Labels { get; set; }

	public Grade Grade { get; set; }

	public Grade? MaybeGrade { get; set; }

	public Mark? Mark { get; set; }

	public OffsetDateTime Planned { get; set; }

	public OffsetDateTime? MaybePlanned { get; set; }

	/// <summary>UTC kept in <c>timestamp without time zone</c>, through the converter the PostgreSQL page shows.</summary>
	public DateTime Recorded { get; set; }

	public DateTime? MaybeRecorded { get; set; }

	/// <summary>Beside the two above, a column of the type Npgsql maps a <see cref="DateTime" /> to by default.</summary>
	public DateTime Zoned { get; set; }

	/// <summary>The same UTC in <c>timestamp without time zone[]</c>, where the converter sits on the element.</summary>
	public List<DateTime> StoredMoments { get; set; } = [];

	public List<ValueShapeChild> Children { get; set; } = [];

}

public sealed class ValueShapeNote {

	public TimeOnly Time { get; set; }

	public float Weight { get; set; }

}

public sealed class ValueShapeChild {

	public int Id { get; set; }

	public string Name { get; set; } = "";

	/// <summary>A column that folds case: <c>NOCASE</c> on SQLite, <c>citext</c> on PostgreSQL.</summary>
	public string Code { get; set; } = "";

	public Tally Tally { get; set; }

	public TimeOnly Time { get; set; }

	/// <summary>UTC kept the way <see cref="ValueShape.Recorded" /> is.</summary>
	public DateTime Recorded { get; set; }

	public string? Nick { get; set; }

	public float Weight { get; set; }

	public double Ratio { get; set; }

	public ulong Serial { get; set; }

	public Slot Slot { get; set; }

	public Slot? MaybeSlot { get; set; }

	public Load Load { get; set; }

	public List<string> Marks { get; set; } = [];

}

public sealed class ValueShapeDbContext(DbContextOptions<ValueShapeDbContext> options) : DbContext(options) {

	public DbSet<ValueShape> Shapes => Set<ValueShape>();

	protected override void OnModelCreating(ModelBuilder modelBuilder) {

		var points = new ValueConverter<Grade, int>(grade => grade.Points, value => new Grade { Points = value });
		var start = new ValueConverter<Slot, TimeOnly>(slot => slot.Start, value => new Slot(value));
		// Into the type Npgsql writes to timestamptz, and refuses unless the offset is zero.
		var moment = new ValueConverter<OffsetDateTime, DateTimeOffset>(value => value.ToDateTimeOffset(), value => OffsetDateTime.FromDateTimeOffset(value));
		var utc = new ValueConverter<DateTime, DateTime>(value => DateTime.SpecifyKind(value, DateTimeKind.Unspecified), value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

		modelBuilder.Entity<ValueShape>().Property(shape => shape.Grade).HasConversion(points);
		modelBuilder.Entity<ValueShape>().Property(shape => shape.MaybeGrade).HasConversion(points);
		modelBuilder.Entity<ValueShape>().Property(shape => shape.Mark).HasConversion(mark => mark!.Text, value => new Mark(value));
		modelBuilder.Entity<ValueShape>().Property(shape => shape.Planned).HasConversion(moment);
		modelBuilder.Entity<ValueShape>().Property(shape => shape.MaybePlanned).HasConversion(moment);
		modelBuilder.Entity<ValueShapeChild>().Property(child => child.Slot).HasConversion(start);
		modelBuilder.Entity<ValueShapeChild>().Property(child => child.MaybeSlot).HasConversion(start);
		modelBuilder.Entity<ValueShapeChild>().Property(child => child.Load).HasConversion(load => load.Kilograms, value => new Load(value));
		modelBuilder.Entity<ValueShapeChild>().Property(child => child.Tally).HasConversion(tally => tally.Count, value => new Tally { Count = value });
		modelBuilder.Entity<ValueShape>().OwnsOne(shape => shape.Note, note => note.ToJson());
		var code = modelBuilder.Entity<ValueShapeChild>().Property(child => child.Code);
		if (Database.IsSqlite()) code.UseCollation("NOCASE");

		var recorded = modelBuilder.Entity<ValueShape>().Property(shape => shape.Recorded).HasConversion(utc);
		var maybeRecorded = modelBuilder.Entity<ValueShape>().Property(shape => shape.MaybeRecorded).HasConversion(utc);
		var zoned = modelBuilder.Entity<ValueShape>().Property(shape => shape.Zoned);
		var childRecorded = modelBuilder.Entity<ValueShapeChild>().Property(child => child.Recorded).HasConversion(utc);
		var moments = modelBuilder.Entity<ValueShape>().PrimitiveCollection(shape => shape.StoredMoments).ElementType();
		moments.HasConversion(utc);

		if (!Database.IsNpgsql()) return;

		modelBuilder.HasPostgresExtension("citext");
		code.HasColumnType("citext");
		recorded.HasColumnType("timestamp without time zone");
		maybeRecorded.HasColumnType("timestamp without time zone");
		zoned.HasColumnType("timestamp with time zone");
		childRecorded.HasColumnType("timestamp without time zone");
		moments.HasStoreType("timestamp without time zone");

	}

}

/// <summary>Where a request runs. The four have to answer alike, except where a value keeps its offset in memory.</summary>
public enum ShapeLeg {

	Memory,
	/// <summary>EF Core's own in-memory provider, which translates a query and has no relational column.</summary>
	EfInMemory,

	Sqlite,
	PostgreSql

}

/// <summary>
///     The same four rows in a list, in EF Core's in-memory provider, in a SQLite in-memory database and, when
///     <see cref="PostgreSqlFixture.IsAvailable" />, on a PostgreSQL server. The server leg drops and recreates a
///     database of its own, named after the one the connection string names, so it never meets the other fixture's.
/// </summary>
public sealed class ValueShapeFixture : IAsyncLifetime {

	private SqliteConnection _connection = null!;
	private DbContextOptions<ValueShapeDbContext> _sqlite = null!;
	private DbContextOptions<ValueShapeDbContext>? _postgreSql;

	private readonly DbContextOptions<ValueShapeDbContext> _efInMemory = new DbContextOptionsBuilder<ValueShapeDbContext>()
		.UseInMemoryDatabase("value-shapes", new InMemoryDatabaseRoot())
		.Options;

	public async ValueTask InitializeAsync() {

		// The :memory: database lives as long as its connection, so the fixture owns one for its lifetime.
		_connection = new SqliteConnection("Filename=:memory:");
		await _connection.OpenAsync();

		_sqlite = new DbContextOptionsBuilder<ValueShapeDbContext>().UseSqlite(_connection).Options;
		await SeedAsync(_sqlite);
		await SeedAsync(_efInMemory);

		if (!PostgreSqlFixture.IsAvailable) return;

		var target = new NpgsqlConnectionStringBuilder(PostgreSqlFixture.ConnectionString);
		target.Database = "pagination_shapes_" + target.Database;
		// Without statistics the planner expects a long $contains list to be expensive enough for JIT, and compiling
		// its 900 subqueries takes longer than the command timeout, for a statement that then runs in milliseconds.
		target.Options += " -c jit=off";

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
		var eight = new LocalDateTime(2026, 8, 2, 8, 0).WithOffset(Offset.Zero);
		var nine = eight.PlusHours(1);
		var ten = new DateTime(2026, 8, 2, 10, 0, 0, DateTimeKind.Utc);

		return [
			new() {
				Id = 1, At = whole, MaybeAt = whole, Length = TimeSpan.FromHours(1), StoredTimes = [whole, fraction],
				MaybeStoredTimes = [whole], StoredWeights = [0.1f, 0.5f], Note = new ValueShapeNote { Time = whole, Weight = 0.1f },
				Numbers = [1, 2, 3], Labels = ["a", "b"], Grade = new Grade { Points = 10 }, MaybeGrade = new Grade { Points = 10 }, Mark = new Mark("a"),
				Planned = eight, MaybePlanned = eight, Recorded = ten, MaybeRecorded = ten, Zoned = ten,
				StoredMoments = [ten, ten.AddHours(1)],
				Children = [
					new ValueShapeChild { Id = 1, Name = "ann", Code = "abc", Tally = new Tally { Count = 1 }, Nick = "ann", Time = whole, Recorded = ten, Weight = 0.1f, Ratio = ratio, Serial = ulong.MaxValue, Slot = new Slot(whole), MaybeSlot = new Slot(whole), Load = new Load(0.1f), Marks = ["x", "y"] },
					new ValueShapeChild { Id = 2, Name = "bob", Code = "def", Tally = new Tally { Count = 2 }, Time = fraction, Recorded = ten.AddHours(1), Weight = 0.5f, Slot = new Slot(fraction), Load = new Load(0.5f), Marks = ["x"] }
				]
			},
			new() {
				Id = 2, At = fraction, MaybeAt = fraction, Length = TimeSpan.FromMilliseconds(5_400_250), StoredTimes = [whole], StoredWeights = [0.1f],
				Numbers = [1], Labels = ["a"], Grade = new Grade { Points = 20 }, MaybeGrade = new Grade { Points = 20 }, Mark = new Mark("b"),
				Planned = nine, MaybePlanned = eight, Recorded = ten.AddHours(1), MaybeRecorded = ten, Zoned = ten.AddHours(1), StoredMoments = [ten],
				Children = [new ValueShapeChild { Id = 3, Name = "ann", Code = "ghi", Tally = new Tally { Count = 1 }, Nick = "ann", Time = whole, Recorded = ten, Weight = 0.1f, Ratio = ratio, Serial = ulong.MaxValue, Slot = new Slot(whole), Load = new Load(0.1f) }]
			},
			new() {
				Id = 3, At = new TimeOnly(23, 59, 59), MaybeAt = whole, Length = TimeSpan.FromHours(2), StoredTimes = [fraction], Note = new ValueShapeNote { Time = fraction, Weight = 2 },
				Numbers = [2, 3], Labels = [], Grade = new Grade { Points = 10 }, MaybeGrade = new Grade { Points = 20 },
				// Ten in UTC, so a value written as ten at another offset must not find it.
				Planned = eight.PlusHours(2), MaybePlanned = nine, Recorded = ten.AddHours(2), MaybeRecorded = ten.AddHours(1), Zoned = ten.AddHours(2),
				Children = [new ValueShapeChild { Id = 4, Name = "cid", Time = fraction, Recorded = ten.AddHours(1), Weight = 2, Marks = ["y"] }]
			},
			// Everything that can be empty or null is.
			new() { Id = 4, Recorded = ten.AddDays(-1), Zoned = ten.AddDays(-1) }
		];

	}

	/// <summary>Theory rows that ask each case on each leg.</summary>
	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> OnEveryLeg(params (string, string, int[])[] cases) { return new MatrixTheoryData<ShapeLeg, (string, string, int[])>(Enum.GetValues<ShapeLeg>(), cases); }

	/// <summary>Theory rows without EF Core's in-memory provider, which translates no condition on an element of a stored collection.</summary>
	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> OnEveryLegButEfInMemory(params (string, string, int[])[] cases) { return new MatrixTheoryData<ShapeLeg, (string, string, int[])>([ShapeLeg.Memory, ShapeLeg.Sqlite, ShapeLeg.PostgreSql], cases); }

	/// <summary>Theory rows that ask each case on the two database legs only.</summary>
	public static MatrixTheoryData<ShapeLeg, (string Field, string Criterion, int[] Ids)> OnEveryDatabase(params (string, string, int[])[] cases) { return new MatrixTheoryData<ShapeLeg, (string, string, int[])>([ShapeLeg.Sqlite, ShapeLeg.PostgreSql], cases); }

	/// <summary>The ids the request selects on <paramref name="leg" />, in id order.</summary>
	public async Task<int[]> IdsAsync(ShapeLeg leg, PaginateConfig<ValueShape> config, PaginateQuery request) {

		if (leg == ShapeLeg.Memory) return [.. Rows().AsQueryable().ApplyPaginateFilters(request, config).Query.Select(shape => shape.Id).Order()];

		await using var context = CreateContext(leg);
		return await context.Shapes.ApplyPaginateFilters(request, config).Query.Select(shape => shape.Id).Order().ToArrayAsync(TestContext.Current.CancellationToken);

	}

	/// <summary>The composed statement on one of the two database legs, without the parameter listing in front of it. EF Core ends its lines the way the platform does.</summary>
	public string Statement(ShapeLeg leg, PaginateConfig<ValueShape> config, PaginateQuery request) {
		using var context = CreateContext(leg);
		string sql = context.Shapes.ApplyPaginateFilters(request, config).Query.ToQueryString().ReplaceLineEndings("\n");
		return sql[sql.IndexOf("SELECT", StringComparison.Ordinal)..];
	}

	public ValueShapeDbContext CreateContext(ShapeLeg leg) {
		if (leg == ShapeLeg.Sqlite) return new ValueShapeDbContext(_sqlite);
		if (leg == ShapeLeg.EfInMemory) return new ValueShapeDbContext(_efInMemory);

		Assert.SkipUnless(PostgreSqlFixture.IsAvailable, PostgreSqlLegTests.Gate);
		return new ValueShapeDbContext(_postgreSql!);
	}

}
