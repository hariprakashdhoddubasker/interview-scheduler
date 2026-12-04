using System.Text.Json;

namespace InterviewScheduler.Outbox;

public static class OutboxMessageTypes
{
    public const string Email = "notification.email";

    public const string Sms = "notification.sms";

    public static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
}
