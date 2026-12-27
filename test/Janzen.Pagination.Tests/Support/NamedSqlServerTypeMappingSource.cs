#pragma warning disable EF1001 // The SQLite source is internal API; deriving from it keeps the context translatable.

using Microsoft.EntityFrameworkCore.Sqlite.Storage.Internal;
using Microsoft.EntityFrameworkCore.Storage;

// The namespace of the SQL Server provider's own source, which is what the engine recognizes the provider by.
namespace Microsoft.EntityFrameworkCore.SqlServer.Storage.Internal;

/// <summary>Makes a SQLite context look like SQL Server to the engine, whose provider is not referenced here.</summary>
public sealed class NamedSqlServerTypeMappingSource(
	TypeMappingSourceDependencies dependencies,
	RelationalTypeMappingSourceDependencies relationalDependencies
) : SqliteTypeMappingSource(dependencies, relationalDependencies);
