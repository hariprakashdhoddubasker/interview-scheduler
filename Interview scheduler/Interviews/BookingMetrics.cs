using System.Diagnostics.Metrics;

namespace InterviewScheduler.Interviews;

/// <summary>
/// Booking instruments, on the "InterviewScheduler.Bookings" meter.
/// <list type="bullet">
/// <item><c>booking.notification.skipped</c>: counter, notifications not sent for a committed booking, tagged
/// <c>notification.channel</c> (sms, all) and <c>notification.skip_reason</c> (no_phone, no_hiring_manager).
/// Any increase means a hiring manager's contact details need fixing.</item>
/// </list>
/// </summary>
public sealed class BookingMetrics
{
    public const string MeterName = "InterviewScheduler.Bookings";

    private readonly Counter<long> _notificationsSkipped;

    public BookingMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _notificationsSkipped = meter.CreateCounter<long>(
            "booking.notification.skipped",
            "{notification}",
            "Notifications not sent for a booking because the hiring manager cannot be reached on that channel.");
    }

    public void RecordNotificationSkipped(string channel, string reason) =>
        _notificationsSkipped.Add(1,
            new KeyValuePair<string, object?>("notification.channel", channel),
            new KeyValuePair<string, object?>("notification.skip_reason", reason));

    public static class Channels
    {
        public const string Sms = "sms";

        /// <summary>Email and SMS.</summary>
        public const string All = "all";
    }

    public static class SkipReasons
    {
        public const string NoPhone = "no_phone";
        public const string NoHiringManager = "no_hiring_manager";
    }
}
