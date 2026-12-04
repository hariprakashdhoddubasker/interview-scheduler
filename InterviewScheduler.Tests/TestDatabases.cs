using Microsoft.Data.SqlClient;

namespace InterviewScheduler.Tests;

public enum TestDatabase
{
    Sqlite,
    SqlServer,
}

/// <summary>
/// SQLite always runs. SQL Server, the production database, runs too when INTERVIEW_SCHEDULER_TEST_SQLSERVER holds a
/// connection string to a server (no database name), for example
/// "Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true".
/// Each test then gets its own database, built by the real migrations and dropped afterwards.
/// </summary>
public static class TestDatabases
{
    public const string SqlServerVariable = "INTERVIEW_SCHEDULER_TEST_SQLSERVER";

    public static string? SqlServer => Environment.GetEnvironmentVariable(SqlServerVariable);

    public static TheoryData<TestDatabase> Available
    {
        get
        {
            var databases = new TheoryData<TestDatabase> { TestDatabase.Sqlite };
            if (!string.IsNullOrWhiteSpace(SqlServer))
            {
                databases.Add(TestDatabase.SqlServer);
            }

            return databases;
        }
    }

    public static string SqlServerConnectionString(string database) =>
        new SqlConnectionStringBuilder(SqlServer) { InitialCatalog = database }.ConnectionString;
}

/// <summary>A test that needs SQL Server; skipped unless <see cref="TestDatabases.SqlServerVariable"/> is set.</summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(TestDatabases.SqlServer))
        {
            Skip = $"Set {TestDatabases.SqlServerVariable} to run against SQL Server.";
        }
    }
}
