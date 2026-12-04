using System.Globalization;
using System.Threading.RateLimiting;
using InterviewScheduler.Tenancy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace InterviewScheduler.RateLimiting;

public static class RateLimitPolicies
{
    public const string BookingPerOrganisation = "booking-per-organisation";
}

public static partial class RateLimitingExtensions
{
    public static IServiceCollection AddSchedulerRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<BookingRateLimitOptions>()
            .Bind(configuration.GetSection(BookingRateLimitOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.AddPolicy(RateLimitPolicies.BookingPerOrganisation, httpContext =>
            {
                // Partitioned by the organisation on the token, so one busy organisation cannot use up another's
                // allowance. A request without one is let through here: authorisation rejects it straight after.
                var tenant = httpContext.User.ToTenantContext();
                if (tenant is null)
                {
                    return RateLimitPartition.GetNoLimiter(Guid.Empty);
                }

                var settings = httpContext.RequestServices.GetRequiredService<IOptions<BookingRateLimitOptions>>().Value;
                return RateLimitPartition.GetTokenBucketLimiter(tenant.OrgId, _ => new TokenBucketRateLimiterOptions
                {
                    TokenLimit = settings.TokenLimit,
                    TokensPerPeriod = settings.TokensPerPeriod,
                    ReplenishmentPeriod = settings.ReplenishmentPeriod,
                    QueueLimit = 0,
                    AutoReplenishment = true,
                });
            });

            options.OnRejected = async (context, cancellationToken) =>
            {
                var http = context.HttpContext;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    http.Response.Headers.RetryAfter =
                        Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(RateLimitingExtensions));
                LogRejected(logger, http.User.ToTenantContext()?.OrgId ?? Guid.Empty, http.Request.Path);

                await http.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = http,
                    ProblemDetails = new ProblemDetails
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = "Too many booking requests for your organisation. Retry after the time in the Retry-After header.",
                    },
                });
            };
        });

        return services;
    }

    [LoggerMessage(EventId = 3001, Level = LogLevel.Warning,
        Message = "Rate limit reached for organisation {OrgId} on {Path}; request rejected with 429")]
    private static partial void LogRejected(ILogger logger, Guid orgId, PathString path);
}
