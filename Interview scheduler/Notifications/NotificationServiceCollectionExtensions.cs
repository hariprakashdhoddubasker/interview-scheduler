using Microsoft.Extensions.Options;

namespace InterviewScheduler.Notifications;

public static class NotificationServiceCollectionExtensions
{
    public static IServiceCollection AddNotifications(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<NotifyOptions>()
            .Bind(configuration.GetSection(NotifyOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddHttpClient<INotificationSender, NotifyHttpClient>((sp, client) =>
                client.BaseAddress = sp.GetRequiredService<IOptions<NotifyOptions>>().Value.BaseUrl)
            // Timeouts, short retries and a circuit breaker per call. The outbox retries again later on top of this.
            .AddStandardResilienceHandler();

        return services;
    }
}
