using System.Diagnostics;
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
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;
using Microsoft.Extensions.Time.Testing;

namespace InterviewScheduler.Tests;

/// <summary>
/// Hosts the real app on a throwaway database (a SQLite file, or a SQL Server database created by the real
/// migrations), with the development header sign-in, a fixed clock,
/// a recording notification sender and the background outbox processor turned off (tests drive it).
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{

    public static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"interview-scheduler-tests-{Guid.NewGuid():N}.db");
    private readonly string _sqlServerDatabase = $"InterviewSchedulerTests_{Guid.NewGuid():N}";
    private int _cleanedUp;

    public TestDatabase Database { get; init; } = TestDatabase.Sqlite;

    /// <summary>
    /// Every span the app records, via the OpenTelemetry in-memory exporter. Tracing listens process-wide, so this can
    /// include spans from other tests' apps running in parallel: filter by trace id.
    /// </summary>
    public SpanCollection Spans { get; } = new();

    /// <summary>Use the real notify HTTP client (point Notify:BaseUrl at a fake server) instead of the recording sender.</summary>
    public bool UseRealNotifyClient { get; init; }

    /// <summary>
    /// SQL Server only. Migrations run as their own step before the app starts, as in deployment. Null applies all;
    /// a migration name stops there (to test an app started against an older schema).
    /// </summary>
    public string? MigrateSqlServerTo { get; init; }

    /// <summary>EF Core interceptors added to the app's DbContext.</summary>
    public IReadOnlyList<IInterceptor> Interceptors { get; init; } = [];

    public FakeTimeProvider Clock { get; } = new(Now);

    public RecordingNotificationSender Notifications { get; } = new();

    public TestLogSink Logs { get; } = new();

    /// <summary>Extra host configuration, applied after the defaults so it can override them.</summary>
    public Action<IWebHostBuilder>? Configure { get; init; }

    public string DatabasePath => _databasePath;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Authentication:UseDevelopmentHeaders", "true");
        if (Database == TestDatabase.SqlServer)
        {
            builder.UseSetting("Database:Provider", "SqlServer");
            builder.UseSetting("Database:ConnectionString", TestDatabases.SqlServerConnectionString(_sqlServerDatabase));
            builder.UseSetting("Database:InitialiseOnStartup", "false"); // migrated beforehand, see CreateHost
        }
        else
        {
            builder.UseSetting("Database:Provider", "Sqlite");
            builder.UseSetting("Database:ConnectionString", $"Data Source={_databasePath};Pooling=False");
            builder.UseSetting("Database:InitialiseOnStartup", "true");
        }

        builder.UseSetting("Database:SeedDemoData", "false");
        builder.UseSetting("Outbox:Enabled", "false");
        builder.UseSetting("Outbox:MaxAttempts", "3");
        builder.UseSetting("Idempotency:CleanupEnabled", "false");
        builder.UseSetting("RateLimiting:Booking:TokenLimit", "10000"); // RateLimitingTests set their own

        builder.ConfigureLogging(logging => logging.AddProvider(Logs));

        // Last, so a test can override any of the settings above.
        Configure?.Invoke(builder);

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            if (!UseRealNotifyClient)
            {
                services.RemoveAll<INotificationSender>();
                services.AddSingleton<INotificationSender>(Notifications);
            }

            services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(Spans));
            foreach (var interceptor in Interceptors)
            {
                services.AddSingleton(interceptor);
            }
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
    public async Task<TestOrg> CreateOrgAsync(int hiringManagers = 1, int phonelessHiringManagers = 0)
    {
        var org = new TestOrg(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Enumerable.Range(0, hiringManagers).Select(_ => Guid.NewGuid()).ToArray(),
            Enumerable.Range(0, phonelessHiringManagers).Select(_ => Guid.NewGuid()).ToArray());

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

            foreach (var phonelessId in org.PhonelessHiringManagerIds)
            {
                db.Users.Add(new User(phonelessId, org.OrgId, "Pat Phoneless", UserRole.HiringManager, "pat@example.com", null));
            }

            db.Candidates.Add(new Candidate(org.CandidateId, org.OrgId, "Carl Candidate", null, null));
            db.Candidates.Add(new Candidate(org.SecondCandidateId, org.OrgId, "Cora Candidate", null, null));
            await db.SaveChangesAsync();
        }

        return org;
    }

    /// <summary>Changes a user's role directly in the database, as an administrator would.</summary>
    public Task SetRoleAsync(Guid orgId, Guid userId, UserRole role) =>
        InOrgAsync(orgId, db => db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, role)));

    /// <summary>Runs <paramref name="action"/> with a DbContext acting as <paramref name="orgId"/>.</summary>
    public async Task<T> InOrgAsync<T>(Guid orgId, Func<SchedulerDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        using var _ = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().BeginScope(new TenantContext(orgId, Guid.Empty));
        return await action(scope.ServiceProvider.GetRequiredService<SchedulerDbContext>());
    }

    /// <summary>Applies SQL Server migrations, as the deployment's migration step does. Up to the latest by default.</summary>
    public void MigrateSqlServer(string? targetMigration = null)
    {
        using var db = NewSqlServerContext();
        db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().Migrate(targetMigration);
    }

    /// <summary>Spans of one trace, in the order they finished.</summary>
    public IReadOnlyList<Activity> SpansOf(ActivityTraceId traceId)
    {
        return Spans.Snapshot().Where(s => s.TraceId == traceId).ToList();
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        if (Database == TestDatabase.SqlServer)
        {
            MigrateSqlServer(MigrateSqlServerTo);
        }

        return base.CreateHost(builder);
    }

    private SchedulerDbContext NewSqlServerContext() =>
        new(new DbContextOptionsBuilder<SchedulerDbContext>()
                .UseSqlServer(TestDatabases.SqlServerConnectionString(_sqlServerDatabase))
                .Options,
            new NoTenantAccessor());

    /// <summary>Writes an outbox message directly, in any state, for cleanup and metrics tests.</summary>
    public async Task<Guid> AddOutboxMessageAsync(
        Guid orgId, DateTime createdAtUtc, DateTime? processedAtUtc = null, int attemptCount = 0)
    {
        var message = OutboxMessage.Create(orgId, InterviewScheduler.Outbox.OutboxMessageTypes.Email, "{}", createdAtUtc);
        await InOrgAsync(orgId, async db =>
        {
            db.OutboxMessages.Add(message);
            await db.SaveChangesAsync();
            return await db.OutboxMessages.Where(m => m.Id == message.Id).ExecuteUpdateAsync(s => s
                .SetProperty(m => m.ProcessedAtUtc, processedAtUtc)
                .SetProperty(m => m.AttemptCount, attemptCount));
        });
        return message.Id;
    }

    protected override void Dispose(bool disposing)
    {
        // The base class re-enters this method from DisposeAsync after the app has been disposed,
        // so clean up with a context of our own, and only once.
        base.Dispose(disposing);
        if (!disposing || Interlocked.Exchange(ref _cleanedUp, 1) == 1)
        {
            return;
        }

        if (Database == TestDatabase.SqlServer)
        {
            using var db = NewSqlServerContext();
            db.Database.EnsureDeleted();
        }

        File.Delete(_databasePath);
    }
}

public sealed record TestOrg(
    Guid OrgId,
    Guid RecruiterId,
    Guid InterviewerId,
    Guid CandidateId,
    Guid SecondCandidateId,
    Guid[] HiringManagerIds,
    Guid[] PhonelessHiringManagerIds);
