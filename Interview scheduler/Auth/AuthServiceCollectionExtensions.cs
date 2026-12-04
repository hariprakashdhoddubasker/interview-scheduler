using InterviewScheduler.Tenancy;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;

namespace InterviewScheduler.Auth;

public static class AuthServiceCollectionExtensions
{
    /// <summary>
    /// Users sign in upstream and arrive with a bearer token carrying "sub" and "org_id".
    /// Every endpoint requires such a user unless marked [AllowAnonymous].
    /// </summary>
    public static IServiceCollection AddTenantAuthentication(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var useDevelopmentHeaders = configuration.GetValue<bool>("Authentication:UseDevelopmentHeaders");
        if (useDevelopmentHeaders && !environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                "Authentication:UseDevelopmentHeaders is only allowed in the Development environment.");
        }

        if (useDevelopmentHeaders)
        {
            services.AddAuthentication(DevelopmentHeaderAuthenticationHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, DevelopmentHeaderAuthenticationHandler>(
                    DevelopmentHeaderAuthenticationHandler.SchemeName, null);
        }
        else
        {
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options => configuration.GetSection("Authentication:JwtBearer").Bind(options));
        }

        // Every endpoint needs a signed-in user with an organisation. An endpoint naming its own policy replaces the
        // fallback, so the booking policy repeats that requirement before adding its own.
        var tenantUser = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireAssertion(context => context.User.ToTenantContext() is not null)
            .Build();

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(tenantUser)
            .AddPolicy(AuthorizationPolicies.BookInterviews, policy => policy
                .Combine(tenantUser)
                .AddRequirements(new CanBookInterviewsRequirement()));
        services.AddScoped<IAuthorizationHandler, CanBookInterviewsHandler>();

        services.AddHttpContextAccessor();
        services.AddScoped<ITenantContextAccessor, TenantContextAccessor>();

        return services;
    }
}
