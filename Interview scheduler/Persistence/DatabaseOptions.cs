using System.ComponentModel.DataAnnotations;

namespace InterviewScheduler.Persistence;

public enum DatabaseProvider
{
    SqlServer = 1,

    /// <summary>Local development and tests only.</summary>
    Sqlite = 2,
}

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    public DatabaseProvider Provider { get; init; } = DatabaseProvider.SqlServer;

    [Required]
    public string ConnectionString { get; init; } = string.Empty;

    /// <summary>
    /// Creates the SQLite development database from the model at startup. Not allowed with SQL Server: there the
    /// schema is changed only by the migration bundle, run as its own step before the app is deployed (see README),
    /// so that several instances never race to migrate and the app never needs rights to change the schema.
    /// </summary>
    public bool InitialiseOnStartup { get; init; }

    /// <summary>Inserts the demo organisations from <see cref="DemoData"/>. Development only.</summary>
    public bool SeedDemoData { get; init; }
}
