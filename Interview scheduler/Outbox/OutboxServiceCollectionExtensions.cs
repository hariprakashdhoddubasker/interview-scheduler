namespace InterviewScheduler.Outbox;

public static class OutboxServiceCollectionExtensions
{
    public static IServiceCollection AddOutbox(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(OutboxOptions.SectionName);
        services.AddOptions<OutboxOptions>().Bind(section).ValidateDataAnnotations().ValidateOnStart();
        services.AddScoped<OutboxDispatcher>();

        if (section.GetValue(nameof(OutboxOptions.Enabled), defaultValue: true))
        {
            services.AddHostedService<OutboxProcessor>();
        }

        return services;
    }
}
