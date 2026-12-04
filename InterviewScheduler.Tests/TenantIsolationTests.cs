using InterviewScheduler.Domain;
using InterviewScheduler.Persistence;
using InterviewScheduler.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InterviewScheduler.Tests;

public sealed class TenantIsolationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Queries_only_see_the_current_organisation()
    {
        var acme = await factory.CreateOrgAsync();
        var globex = await factory.CreateOrgAsync();

        var visible = await factory.InOrgAsync(acme.OrgId, db => db.Candidates.Select(c => c.Id).ToListAsync());

        Assert.Contains(acme.CandidateId, visible);
        Assert.DoesNotContain(globex.CandidateId, visible);
    }

    [Fact]
    public async Task Without_a_tenant_queries_return_nothing()
    {
        await factory.CreateOrgAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();

        Assert.Empty(await db.Candidates.ToListAsync());
        Assert.Empty(await db.Users.ToListAsync());
    }

    [Fact]
    public async Task Saving_another_organisations_data_is_refused()
    {
        var acme = await factory.CreateOrgAsync();
        var globex = await factory.CreateOrgAsync();

        var error = await Assert.ThrowsAsync<TenantBoundaryViolationException>(() =>
            factory.InOrgAsync(acme.OrgId, db =>
            {
                db.Candidates.Add(new Candidate(Guid.NewGuid(), globex.OrgId, "Smuggled", null, null));
                return db.SaveChangesAsync();
            }));

        Assert.Contains("another organisation", error.Message);
    }

    [Fact]
    public async Task Saving_without_a_tenant_is_refused()
    {
        var acme = await factory.CreateOrgAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();
        db.Candidates.Add(new Candidate(Guid.NewGuid(), acme.OrgId, "No tenant", null, null));

        await Assert.ThrowsAsync<TenantBoundaryViolationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Database_rejects_an_interview_pointing_at_another_organisations_candidate()
    {
        var acme = await factory.CreateOrgAsync();
        var globex = await factory.CreateOrgAsync();
        var now = ApiFactory.Now.UtcDateTime;

        // Passes the SaveChanges check (OrgId is Acme's) but references Globex's candidate:
        // the composite (OrgId, CandidateId) foreign key stops it.
        await Assert.ThrowsAsync<DbUpdateException>(() =>
            factory.InOrgAsync(acme.OrgId, db =>
            {
                db.Interviews.Add(new Interview(Guid.NewGuid(), acme.OrgId, globex.CandidateId, acme.InterviewerId,
                    now.AddDays(1), 60, "carl@example.com", "+447700900123", acme.RecruiterId, now, "test"));
                return db.SaveChangesAsync();
            }));
    }
}
