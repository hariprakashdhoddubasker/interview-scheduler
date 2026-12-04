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
    /// Create or migrate the schema at startup. Fine for development and a single instance;
    /// with several instances, run migrations from the deployment pipeline instead.
    /// </summary>
    public bool InitialiseOnStartup { get; init; }

    /// <summary>Inserts the demo organisations from <see cref="DemoData"/>. Development only.</summary>
    public bool SeedDemoData { get; init; }
}
