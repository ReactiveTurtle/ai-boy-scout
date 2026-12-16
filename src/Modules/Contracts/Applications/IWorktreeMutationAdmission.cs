using ModuleContracts.Plugins;

namespace ModuleContracts.Applications;

/// <summary>Host-only policy, NOT an isolated plugin import. Validates current binding/root,
/// legacy/process/Git context and owns repository/project admission through execution/cleanup.
/// Consumer identity is supplied by the actual private generation, not request input.
/// Absence is refusal; no native launch registry or application Stop belongs here.</summary>
public interface IWorktreeMutationAdmission
{
    Task<IWorktreeMutationAdmissionScope> EnterAsync(string consumerId, WorktreeMutationContext expected, CancellationToken token);
}

/// <summary>Only host may hold this scope. Selected owner comes from binding even before its
/// first launch. A durable requirement must never disappear with a disabled/missing package.
/// Revalidation after awaited owner acquisition must check the same binding and context.</summary>
public interface IWorktreeMutationAdmissionScope : IAsyncDisposable
{
    WorktreeMutationContext Context { get; }
    string? SelectedOwnerId { get; }
    string? RequiredGuardContract { get; }
    Task RevalidateAsync(CancellationToken token);
}
