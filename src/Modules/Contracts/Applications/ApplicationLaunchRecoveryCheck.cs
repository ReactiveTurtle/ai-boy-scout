namespace ModuleContracts.Applications;

/// <summary>Read-only project evidence, never permission, cleanup or a guarantee about unobserved external effects.</summary>
public sealed record ApplicationLaunchRecoveryCheck(bool CanClose, string Fingerprint, string Summary)
{
    /// <summary>Declared read-only response contract for owners without a managed provider export.</summary>
    public const string ContractId = "application-launch-recovery-v1";
}
