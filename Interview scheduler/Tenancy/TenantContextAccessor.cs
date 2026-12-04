namespace InterviewScheduler.Tenancy;

/// <summary>Scoped: resolves the tenant from the signed-in user of the current request.</summary>
internal sealed class TenantContextAccessor(IHttpContextAccessor httpContextAccessor) : ITenantContextAccessor
{
    private TenantContext? _scoped;

    public TenantContext? Current => _scoped ?? httpContextAccessor.HttpContext?.User.ToTenantContext();

    public IDisposable BeginScope(TenantContext tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        var previous = _scoped;
        _scoped = tenant;
        return new Scope(this, previous);
    }

    private sealed class Scope(TenantContextAccessor owner, TenantContext? previous) : IDisposable
    {
        public void Dispose() => owner._scoped = previous;
    }
}
