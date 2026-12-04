using System.Net.Http.Headers;
using InterviewScheduler.Auth;
using InterviewScheduler.Domain;
using InterviewScheduler.Notifications;
using InterviewScheduler.Persistence;
using InterviewScheduler.Tenancy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace InterviewScheduler.Tests;

/// <summary>
/// Hosts the real app on a throwaway SQLite file, with the development header sign-in, a fixed clock,
/// a recording notification sender and the background outbox processor turned off (tests drive it).
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"interview-scheduler-tests-{Guid.NewGuid():N}.db");

    public FakeTimeProvider Clock { get; } = new(Now);

    public RecordingNotificationSender Notifications { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Authentication:UseDevelopmentHeaders", "true");
        builder.UseSetting("Database:Provider", "Sqlite");
        builder.UseSetting("Database:ConnectionString", $"Data Source={_databasePath};Pooling=False");
        builder.UseSetting("Database:InitialiseOnStartup", "true");
        builder.UseSetting("Database:SeedDemoData", "false");
        builder.UseSetting("Outbox:Enabled", "false");
        builder.UseSetting("Outbox:MaxAttempts", "3");

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            services.RemoveAll<INotificationSender>();
            services.AddSingleton<INotificationSender>(Notifications);
        });
    }

    public HttpClient CreateClientFor(Guid orgId, Guid userId)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(DevelopmentHeaderAuthenticationHandler.OrgIdHeader, orgId.ToString());
        client.DefaultRequestHeaders.Add(DevelopmentHeaderAuthenticationHandler.UserIdHeader, userId.ToString());
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    /// <summary>Creates a fresh organisation, so each test has data no other test touches.</summary>
    public async Task<TestOrg> CreateOrgAsync(int hiringManagers = 1)
    {
        var org = new TestOrg(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Enumerable.Range(0, hiringManagers).Select(_ => Guid.NewGuid()).ToArray());

        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();
        db.Organisations.Add(new Organisation(org.OrgId, $"Org {org.OrgId:N}"));
        await db.SaveChangesAsync();

        using (scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().BeginScope(new TenantContext(org.OrgId, org.RecruiterId)))
        {
            db.Users.Add(new User(org.RecruiterId, org.OrgId, "Riya Recruiter", UserRole.Recruiter, "riya@example.com", null));
            db.Users.Add(new User(org.InterviewerId, org.OrgId, "Ivan Interviewer", UserRole.Interviewer, "ivan@example.com", null));
            for (var i = 0; i < org.HiringManagerIds.Length; i++)
            {
                db.Users.Add(new User(org.HiringManagerIds[i], org.OrgId, $"Hana Manager {i}", UserRole.HiringManager,
                    $"hana{i}@example.com", $"+4477009000{i:D2}"));
            }

            db.Candidates.Add(new Candidate(org.CandidateId, org.OrgId, "Carl Candidate", null, null));
            await db.SaveChangesAsync();
        }

        return org;
    }

    /// <summary>Runs <paramref name="action"/> with a DbContext acting as <paramref name="orgId"/>.</summary>
    public async Task<T> InOrgAsync<T>(Guid orgId, Func<SchedulerDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        using var _ = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().BeginScope(new TenantContext(orgId, Guid.Empty));
        return await action(scope.ServiceProvider.GetRequiredService<SchedulerDbContext>());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            File.Delete(_databasePath);
        }
    }
}

public sealed record TestOrg(Guid OrgId, Guid RecruiterId, Guid InterviewerId, Guid CandidateId, Guid[] HiringManagerIds);
