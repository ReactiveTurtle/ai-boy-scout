namespace ModuleContracts.Sessions;

/// <summary>User-created empty sessions, with durable request identity. No prompts, blanket grants or provider fallback.</summary>
public interface IUserChatSessions
{
    Task<IReadOnlyList<UserChatProject>> ProjectsAsync(string consumer, CancellationToken token);
    Task<IReadOnlyList<UserChatDirectory>> DirectoriesAsync(string consumer, Guid projectId, CancellationToken token);
    Task<IReadOnlyList<UserChatModel>> ModelsAsync(string consumer, Guid projectId, string directory, CancellationToken token);
    Task<UserChatCreation> CreateAsync(string consumer, CreateUserChatRequest request, CancellationToken token);
    Task<UserChatCreation?> ReadAsync(string consumer, Guid projectId, Guid requestId, CancellationToken token);
    Task<UserChatCreation> CheckAsync(string consumer, Guid projectId, Guid requestId, CancellationToken token);
    Task<UserChatCreation> DecideAsync(string consumer, Guid projectId, Guid requestId, long decisionId, string option, CancellationToken token);
}

public sealed record UserChatProject(Guid Id, string Name, bool Available, string? Reason);
public sealed record UserChatDirectory(string Directory, string? Branch);
public sealed record UserChatModel(string Id, string Name, IReadOnlyList<string> Variants);
public sealed record CreateUserChatRequest(Guid RequestId, Guid ProjectId, string Title, string Directory, string Model, string? Variant);
public sealed record UserChatCreation(Guid RequestId, Guid ProjectId, string State, string Title, string Directory,
    string Model, string? Variant, ChatInfo? Chat, string? Error, long? DecisionId, bool DecisionUndelivered);

/// <summary>Host-enforced project/worktree/consumer admission. A missing adapter is unavailable, never unrestricted.</summary>
public interface IUserChatContext
{
    Task<IReadOnlyList<UserChatProject>> ProjectsAsync(string consumer, CancellationToken token);
    Task<IReadOnlyList<UserChatDirectory>> DirectoriesAsync(string consumer, Guid projectId, CancellationToken token);
    Task DemandAsync(string consumer, Guid projectId, string directory, CancellationToken token);
}

/// <summary>Provider-backed model snapshot, owned by SessionManagement. Does not run a model.</summary>
public interface IChatModelCatalog
{
    Task<IReadOnlyList<UserChatModel>> ReadAsync(string directory, CancellationToken token);
}
