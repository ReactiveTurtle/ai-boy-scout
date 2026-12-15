namespace ModuleContracts.Applications;

/// <summary>Read-only project evidence, never permission, cleanup or a guarantee about unobserved external effects.</summary>
public sealed record ApplicationLaunchRecoveryCheck(bool CanClose, string Fingerprint, string Summary);
