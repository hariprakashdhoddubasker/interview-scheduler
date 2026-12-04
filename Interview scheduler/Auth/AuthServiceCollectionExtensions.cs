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

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .RequireAssertion(context => context.User.ToTenantContext() is not null)
                .Build());

        services.AddHttpContextAccessor();
        services.AddScoped<ITenantContextAccessor, TenantContextAccessor>();

        return services;
    }
}
