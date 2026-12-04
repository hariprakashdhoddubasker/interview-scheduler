using InterviewScheduler.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace InterviewScheduler.Tests;

public sealed class MigrationTests
{
    [Fact]
    public void Migrations_are_in_step_with_the_model()
    {
        var options = new DbContextOptionsBuilder<SchedulerDbContext>()
            .UseSqlServer("Server=unused;Database=unused") // never opened
            .Options;
        using var db = new SchedulerDbContext(options, new NoTenantAccessor());

        Assert.False(db.Database.HasPendingModelChanges(), "The model has changed: add a migration.");
    }

    [SqlServerFact]
    public async Task Upgrading_a_database_with_existing_interviews_backfills_the_new_columns()
    {
        var options = new DbContextOptionsBuilder<SchedulerDbContext>()
            .UseSqlServer(TestDatabases.SqlServerConnectionString($"InterviewSchedulerMigrationTest_{Guid.NewGuid():N}"))
            .Options;
        await using var db = new SchedulerDbContext(options, new NoTenantAccessor());
        var migrator = db.GetService<IMigrator>();

        try
        {
            await migrator.MigrateAsync("InitialCreate");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO Organisations (Id, Name) VALUES ('a0000000-0000-0000-0000-000000000001', N'Acme');
                INSERT INTO Users (Id, OrgId, Name, Role, Email, Phone) VALUES
                    ('a0000000-0000-0000-0000-000000000012', 'a0000000-0000-0000-0000-000000000001',
                     N'Ivan', N'Interviewer', N'ivan@acme.example', NULL);
                INSERT INTO Candidates (Id, OrgId, Name, Email, Phone) VALUES
                    ('a0000000-0000-0000-0000-000000000021', 'a0000000-0000-0000-0000-000000000001',
                     N'Carl', N'carl@example.com', N'+447700900123');
                INSERT INTO Interviews (Id, OrgId, CandidateId, InterviewerId, ScheduledAtUtc, CreatedByUserId, CreatedAtUtc) VALUES
                    ('a0000000-0000-0000-0000-000000000031', 'a0000000-0000-0000-0000-000000000001',
                     'a0000000-0000-0000-0000-000000000021', 'a0000000-0000-0000-0000-000000000012',
                     '2027-01-15T09:30:00', 'a0000000-0000-0000-0000-000000000012', '2026-12-01T08:00:00');
                """);

            await migrator.MigrateAsync();

            var interview = await db.Interviews.IgnoreQueryFilters().AsNoTracking().SingleAsync();
            Assert.Equal(60, interview.DurationMinutes);
            Assert.Equal(new DateTime(2027, 1, 15, 10, 30, 0, DateTimeKind.Utc), interview.EndsAtUtc);
            Assert.Equal("carl@example.com", interview.CandidateEmail);
            Assert.Equal("+447700900123", interview.CandidatePhone);
            Assert.Null(interview.CorrelationId); // booked before correlation ids were recorded
            Assert.Equal(0, (await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync()).ScheduleVersion);
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
