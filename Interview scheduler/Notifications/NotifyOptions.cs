using System.ComponentModel.DataAnnotations;

namespace InterviewScheduler.Notifications;

public sealed class NotifyOptions
{
    public const string SectionName = "Notify";

    /// <summary>Base address of the internal notify service; "email" and "sms" are resolved against it.</summary>
    [Required]
    public Uri BaseUrl { get; init; } = new("https://notify.internal/");
}
