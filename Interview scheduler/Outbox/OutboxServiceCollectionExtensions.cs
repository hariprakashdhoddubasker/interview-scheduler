namespace InterviewScheduler.Outbox;

public static class OutboxServiceCollectionExtensions
{
    public static IServiceCollection AddOutbox(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(OutboxOptions.SectionName);
        services.AddOptions<OutboxOptions>().Bind(section).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<OutboxMetrics>();
        services.AddScoped<OutboxDispatcher>();
        services.AddScoped<OutboxCleaner>();
        services.AddScoped<OutboxBacklogSampler>();

        if (section.GetValue(nameof(OutboxOptions.Enabled), defaultValue: true))
        {
            services.AddHostedService<OutboxProcessor>();
            services.AddHostedService<OutboxCleanupService>();
            services.AddHostedService<OutboxBacklogSamplerService>();
        }

        return services;
    }
}
