using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;

namespace ModuleContracts.Plugins;

/// <summary>Presence means the trusted development-chat package was loaded, not permission to execute a job.</summary>
public interface IDevelopmentChatFeature { }

/// <summary>Product dialogue boundary. Existing coordinator history is a read projection, not new TaskChat or approval.
/// Connecting requires the human's explicit role-transition consent; agents must not adopt a session on their own.
/// Host owns admission and SessionManagement owns native access. Unsupported hosts have no direct-send fallback.</summary>
public interface IDevelopmentDialog
{
    Task<JsonObject> ReadAsync(Guid projectId, Guid? ownerId, string? directory, long? before, Guid? requestId, CancellationToken token);
    Task<JsonObject> SendAsync(Guid projectId, HttpRequest request, CancellationToken token);
    Task<JsonObject> ControlAsync(Guid projectId, DevelopmentDialogControl request, CancellationToken token);
    Task<JsonObject> ConnectCoordinatorAsync(Guid projectId, DevelopmentCoordinatorInput request, CancellationToken token) =>
        throw new InvalidOperationException("Host не поддерживает подключение чата координатора. Обновите совместимый host; прямого native fallback нет.");
    Task<JsonObject> CheckCoordinatorAsync(Guid projectId, DevelopmentCoordinatorDecision request, CancellationToken token) =>
        throw new InvalidOperationException("Host не поддерживает восстановление подключения координатора. Требуется совместимый host; исходное намерение сохранено.");
    Task<JsonObject> CoordinatorHistoryAsync(Guid projectId, Guid? ownerId, string? directory, string? cursor, CancellationToken token) =>
        throw new InvalidOperationException("Host не поддерживает историю подключённого координатора. Требуется совместимый host; native fallback запрещён.");
}

public sealed record DevelopmentDialogInput(Guid RequestId, Guid? OwnerId, string? Directory, Guid? ExpectedRunId,
    string Text, string Model, string? Variant);
public sealed record DevelopmentDialogControl(Guid RequestId, Guid OwnerId, long AssignmentId, string Action, int ExpectedRevision);
public sealed record DevelopmentCoordinatorInput(Guid RequestId, Guid? OwnerId, string? Directory, string SessionId, bool AcceptCoordinatorRole);
public sealed record DevelopmentCoordinatorDecision(Guid RequestId, Guid? OwnerId, string? Directory, string Option, long? DecisionId);
