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
        var check = Assert.Single(body.RootElement.GetProperty("checks").EnumerateArray());
        Assert.Equal("database", check.GetProperty("name").GetString());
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
