namespace InterviewScheduler.Tenancy;

/// <summary>The organisation and user a request is acting for.</summary>
public sealed record TenantContext(Guid OrgId, Guid UserId);
