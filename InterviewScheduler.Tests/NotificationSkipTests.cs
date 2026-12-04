using System.Diagnostics.Metrics;
using System.Net;
using InterviewScheduler.Interviews;
using InterviewScheduler.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using static InterviewScheduler.Tests.BookingTestClient;

namespace InterviewScheduler.Tests;

public sealed class NotificationSkipTests : IDisposable
{
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Hiring_manager_without_a_phone_gets_the_email_and_the_skipped_sms_is_logged_and_counted()
    {
        using var skipped = Collect();
        var org = await _factory.CreateOrgAsync(hiringManagers: 1, phonelessHiringManagers: 1);

        var response = await _factory.CreateClientFor(org.OrgId, org.RecruiterId)
            .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var outbox = await _factory.InOrgAsync(org.OrgId, db => db.OutboxMessages.ToListAsync());
        Assert.Equal(2, outbox.Count(m => m.Type == OutboxMessageTypes.Email));
        Assert.Single(outbox, m => m.Type == OutboxMessageTypes.Sms);

        var warning = Assert.Single(_factory.Logs.WithEventId(2005));
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains(org.PhonelessHiringManagerIds[0].ToString(), warning.Message);
        Assert.DoesNotContain("pat@example.com", warning.Message); // ids, not contact details

        var measurement = Assert.Single(skipped.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal(BookingMetrics.Channels.Sms, measurement.Tags["notification.channel"]);
        Assert.Equal(BookingMetrics.SkipReasons.NoPhone, measurement.Tags["notification.skip_reason"]);
    }

    [Fact]
    public async Task Organisation_without_a_hiring_manager_is_logged_and_counted()
    {
        using var skipped = Collect();
        var org = await _factory.CreateOrgAsync(hiringManagers: 0);

        await _factory.CreateClientFor(org.OrgId, org.RecruiterId)
            .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am));

        Assert.Single(_factory.Logs.WithEventId(2002));
        var measurement = Assert.Single(skipped.GetMeasurementSnapshot());
        Assert.Equal(BookingMetrics.Channels.All, measurement.Tags["notification.channel"]);
        Assert.Equal(BookingMetrics.SkipReasons.NoHiringManager, measurement.Tags["notification.skip_reason"]);
    }

    [Fact]
    public async Task Only_committed_bookings_are_reported_not_replays_or_rejected_ones()
    {
        using var skipped = Collect();
        var org = await _factory.CreateOrgAsync(hiringManagers: 0, phonelessHiringManagers: 1);
        var client = _factory.CreateClientFor(org.OrgId, org.RecruiterId);
        var request = Request(org.InterviewerId, Tomorrow10Am);

        await client.BookAsync(org.CandidateId, request, "booking-1");
        await client.BookAsync(org.CandidateId, request, "booking-1"); // replay
        await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddMinutes(30))); // overlap: 409

        Assert.Single(_factory.Logs.WithEventId(2005));
        Assert.Equal(1, skipped.GetMeasurementSnapshot().Sum(m => m.Value));
    }

    [Fact]
    public async Task Hiring_managers_with_phones_skip_nothing()
    {
        using var skipped = Collect();
        var org = await _factory.CreateOrgAsync(hiringManagers: 2);

        await _factory.CreateClientFor(org.OrgId, org.RecruiterId)
            .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am));

        Assert.Empty(skipped.GetMeasurementSnapshot());
        Assert.Empty(_factory.Logs.WithEventId(2005));
    }

    private MetricCollector<long> Collect()
    {
        _factory.Services.GetRequiredService<BookingMetrics>();
        return new MetricCollector<long>(
            _factory.Services.GetRequiredService<IMeterFactory>(), BookingMetrics.MeterName, "booking.notification.skipped");
    }
}
