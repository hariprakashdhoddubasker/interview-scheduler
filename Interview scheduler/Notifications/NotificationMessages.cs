namespace InterviewScheduler.Notifications;

public sealed record EmailNotification(string To, string Subject, string Body);

public sealed record SmsNotification(string To, string Message);
