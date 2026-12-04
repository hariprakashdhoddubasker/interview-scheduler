using InterviewScheduler.Tenancy;

namespace InterviewScheduler.Tests;

/// <summary>For DbContexts built by tests outside the app: no tenant, as in a background job.</summary>
public sealed class NoTenantAccessor : ITenantContextAccessor
{
    public TenantContext? Current => null;

    public IDisposable BeginScope(TenantContext tenant) => throw new NotSupportedException();
}
