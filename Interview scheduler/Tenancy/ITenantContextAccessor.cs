namespace InterviewScheduler.Tenancy;

public interface ITenantContextAccessor
{
    /// <summary>The current tenant, or null outside a signed-in request (for example in a background job).</summary>
    TenantContext? Current { get; }

    /// <summary>
    /// Acts as <paramref name="tenant"/> until the returned scope is disposed.
    /// For trusted code with no request, such as seeding; never use it with a tenant taken from input.
    /// </summary>
    IDisposable BeginScope(TenantContext tenant);
}

public static class TenantContextAccessorExtensions
{
    public static TenantContext GetRequired(this ITenantContextAccessor accessor) =>
        accessor.Current ?? throw new InvalidOperationException(
            "No tenant context. The endpoint must require an authenticated user with an organisation.");
}
