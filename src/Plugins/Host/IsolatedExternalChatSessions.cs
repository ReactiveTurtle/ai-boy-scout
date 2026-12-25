using ModuleContracts.Inbox;
using ModuleContracts.Sessions;

namespace TodoGraph.Plugins.Host;

// Consumer identity is supplied by the actual private generation, not trusted from a plugin argument.
internal sealed class IsolatedExternalChatSessions(IsolatedHostScope scope, string pluginId) : IExternalChatSessions
{
    private IExternalChatSessions Service(string consumer) => consumer == pluginId ? scope.Resolve<IExternalChatSessions>() : throw new InvalidOperationException("External chat consumer не совпадает с вызывающим плагином.");
    public Task<ExternalChatLinkLookup> FindExistingAsync(string consumer, Guid projectId, string directory, string sessionId, CancellationToken token) => Service(consumer).FindExistingAsync(pluginId, projectId, directory, sessionId, token);
    public Task<ExternalInputWakeRetryCheck> CheckInputWakeRetryAsync(string consumer, Guid projectId, Guid linkId, string inputId, CancellationToken token) => Service(consumer).CheckInputWakeRetryAsync(pluginId, projectId, linkId, inputId, token);
    public Task<ExternalInputWakeRetry> RetryInputWakeAsync(string consumer, Guid projectId, Guid linkId, string inputId, ExternalInputWakeRetryRequest request, CancellationToken token) => Service(consumer).RetryInputWakeAsync(pluginId, projectId, linkId, inputId, request, token);
    public Task<ExternalInputWakeRetry> InputWakeRetryAsync(string consumer, Guid projectId, Guid linkId, string inputId, CancellationToken token) => Service(consumer).InputWakeRetryAsync(pluginId, projectId, linkId, inputId, token);
    public Task<ExternalQueuedInputs> QueuedInputsAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token) => Service(consumer).QueuedInputsAsync(pluginId, projectId, linkId, token);
    public Task<ExternalInputWake> WakeInputAsync(string consumer, Guid projectId, Guid linkId, string inputId, ExternalInputWakeRequest request, CancellationToken token) => Service(consumer).WakeInputAsync(pluginId, projectId, linkId, inputId, request, token);
    public Task<ExternalInputWake> InputWakeAsync(string consumer, Guid projectId, Guid linkId, string inputId, CancellationToken token) => Service(consumer).InputWakeAsync(pluginId, projectId, linkId, inputId, token);
    public Task<ExternalChatContractInspection> InspectWorkTurnContractAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token) => Service(consumer).InspectWorkTurnContractAsync(pluginId, projectId, linkId, token);
    public Task<ExternalContinuationReceipt> SubmitContinuationAsync(string consumer, Guid projectId, Guid linkId, ExternalContinuationRequest request, CancellationToken token) => Service(consumer).SubmitContinuationAsync(pluginId, projectId, linkId, request, token);
    public Task<ExternalContinuationReceipt> ObserveContinuationAsync(string consumer, Guid projectId, Guid linkId, Guid requestId, CancellationToken token) => Service(consumer).ObserveContinuationAsync(pluginId, projectId, linkId, requestId, token);
    public Task<ExternalChatWorkTurnFacts> WorkTurnFactsAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token) => Service(consumer).WorkTurnFactsAsync(pluginId, projectId, linkId, token);
    public Task<ExternalChatPendingFacts> PendingFactsAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token) => Service(consumer).PendingFactsAsync(pluginId, projectId, linkId, token);
    public Task<ExternalChatPreview> PreviewAsync(string consumer, Guid projectId, string directory, string sessionId, CancellationToken token) => Service(consumer).PreviewAsync(pluginId, projectId, directory, sessionId, token);
    public Task<ExternalChatLink> AttachAsync(string consumer, Guid projectId, string directory, string sessionId, CancellationToken token) => Service(consumer).AttachAsync(pluginId, projectId, directory, sessionId, token);
    public Task<ExternalChatLink> ReadAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token) => Service(consumer).ReadAsync(pluginId, projectId, linkId, token);
    public Task<ExternalChatMessages> MessagesAsync(string consumer, Guid projectId, Guid linkId, string? cursor, CancellationToken token) => Service(consumer).MessagesAsync(pluginId, projectId, linkId, cursor, token);
    public Task<ExternalChatSend> SendAsync(string consumer, Guid projectId, Guid linkId, Guid requestId, string text, CancellationToken token) => Service(consumer).SendAsync(pluginId, projectId, linkId, requestId, text, token);
    public Task<ExternalChatSend?> CheckAsync(string consumer, Guid projectId, Guid linkId, Guid requestId, CancellationToken token) => Service(consumer).CheckAsync(pluginId, projectId, linkId, requestId, token);
    public Task<ExternalChatSend> DecideAsync(string consumer, Guid projectId, Guid linkId, Guid requestId, long decisionId, string option, CancellationToken token) => Service(consumer).DecideAsync(pluginId, projectId, linkId, requestId, decisionId, option, token);
    public Task<IReadOnlyList<InboxNativePermission>> PermissionsAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token) => Service(consumer).PermissionsAsync(pluginId, projectId, linkId, token);
    public Task<InboxNativePermission> ReplyPermissionAsync(string consumer, Guid projectId, Guid linkId, long id, string decision, CancellationToken token) => Service(consumer).ReplyPermissionAsync(pluginId, projectId, linkId, id, decision, token);
}
