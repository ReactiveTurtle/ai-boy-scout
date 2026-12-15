namespace ModuleContracts.Applications;

/// <summary>Only the configured GET/ownership observation; Passed is not E2E or human acceptance.</summary>
public sealed record ApplicationProbeResult(Guid InstanceId, string Url, string State, int? StatusCode, string? Error, DateTimeOffset ObservedAt);
