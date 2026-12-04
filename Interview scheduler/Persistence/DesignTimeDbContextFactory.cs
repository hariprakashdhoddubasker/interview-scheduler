using InterviewScheduler.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace InterviewScheduler.Persistence;

/// <summary>Used only by "dotnet ef" to build SQL Server migrations; never at runtime.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<SchedulerDbContext>
{
    public SchedulerDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<SchedulerDbContext>()
            .UseSqlServer(@"Server=(localdb)\mssqllocaldb;Database=InterviewScheduler;Trusted_Connection=True")
            .Options;
        return new SchedulerDbContext(options, new NoTenant());
    }

    private sealed class NoTenant : ITenantContextAccessor
    {
        public TenantContext? Current => null;

        public IDisposable BeginScope(TenantContext tenant) => throw new NotSupportedException();
    }
}
