namespace InterviewScheduler.Tenancy;

/// <summary>Thrown when code tries to write data outside the current organisation. Always a bug.</summary>
public sealed class TenantBoundaryViolationException(string message) : InvalidOperationException(message);
