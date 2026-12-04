using InterviewScheduler.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace InterviewScheduler.Persistence;

/// <summary>
/// Used by "dotnet ef" and by the migration bundle; never by the app. The bundle takes its connection string from
/// the Database__ConnectionString environment variable (the same setting the app uses), so the secret is not on the
/// command line; "--connection" also works. Without either it points at LocalDB, for generating migrations.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<SchedulerDbContext>
{
    public SchedulerDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("Database__ConnectionString") is { Length: > 0 } configured
            ? configured
            : @"Server=(localdb)\mssqllocaldb;Database=InterviewScheduler;Trusted_Connection=True";
        var options = new DbContextOptionsBuilder<SchedulerDbContext>()
            .UseSqlServer(connectionString)
            .Options;
        return new SchedulerDbContext(options, new NoTenant());
    }

    private sealed class NoTenant : ITenantContextAccessor
    {
        public TenantContext? Current => null;

        public IDisposable BeginScope(TenantContext tenant) => throw new NotSupportedException();
    }
}
