namespace InterviewScheduler.Idempotency;

public static class IdempotencyServiceCollectionExtensions
{
    public static IServiceCollection AddIdempotency(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(IdempotencyOptions.SectionName);
        services.AddOptions<IdempotencyOptions>().Bind(section).ValidateDataAnnotations().ValidateOnStart();
        services.AddScoped<IdempotencyCleaner>();

        if (section.GetValue(nameof(IdempotencyOptions.CleanupEnabled), defaultValue: true))
        {
            services.AddHostedService<IdempotencyCleanupService>();
        }

        return services;
    }
}
