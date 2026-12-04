using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;

namespace InterviewScheduler.Tests;

public sealed class HealthCheckTests
{
    [Fact]
    public async Task Live_and_ready_are_healthy_and_need_no_sign_in_when_the_database_is_up()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();

        var live = await client.GetAsync("/health/live");
        var ready = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        using var body = JsonDocument.Parse(await ready.Content.ReadAsStringAsync());
        Assert.Equal("Healthy", body.RootElement.GetProperty("status").GetString());
        Assert.Equal(
            ["database", "database-schema"],
            body.RootElement.GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("name").GetString()).Order());
    }

    [SqlServerFact]
    public async Task Ready_fails_until_the_migration_step_has_run_and_the_app_never_migrates_itself()
    {
        using var factory = new ApiFactory { Database = TestDatabase.SqlServer, MigrateSqlServerTo = "InitialCreate" };
        var client = factory.CreateClient();

        var before = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, before.StatusCode);
        using (var body = JsonDocument.Parse(await before.Content.ReadAsStringAsync()))
        {
            var schema = body.RootElement.GetProperty("checks").EnumerateArray()
                .Single(c => c.GetProperty("name").GetString() == "database-schema");
            Assert.Equal("Unhealthy", schema.GetProperty("status").GetString());
        }

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);

        factory.MigrateSqlServer(); // the deployment's migration step

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public void Starting_against_SQL_Server_with_InitialiseOnStartup_is_refused()
    {
        using var factory = new ApiFactory
        {
            Configure = builder =>
            {
                builder.UseSetting("Database:Provider", "SqlServer");
                builder.UseSetting("Database:ConnectionString", "Server=unused;Database=unused");
                builder.UseSetting("Database:InitialiseOnStartup", "true");
            },
        };

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("migration bundle", error.ToString());
    }

    [Fact]
    public async Task Ready_fails_but_live_stays_healthy_when_the_database_is_unreachable()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}", "none.db");
        using var factory = new ApiFactory
        {
            Configure = builder =>
            {
                builder.UseSetting("Database:ConnectionString", $"Data Source={missing};Mode=ReadOnly;Pooling=False");
                builder.UseSetting("Database:InitialiseOnStartup", "false");
            },
        };
        var client = factory.CreateClient();

        var live = await client.GetAsync("/health/live");
        var ready = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        var body = await ready.Content.ReadAsStringAsync();
        Assert.Contains("\"status\":\"Unhealthy\"", body);
        Assert.DoesNotContain("exception", body, StringComparison.OrdinalIgnoreCase);
    }
}
