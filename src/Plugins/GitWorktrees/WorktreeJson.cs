using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

internal static class WorktreeJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { TypeInfoResolver = WorktreeJsonContext.Default };
    internal static readonly JsonSerializerOptions General = new() { TypeInfoResolver = WorktreeJsonContext.Default };
    internal static IResult Result<T>(T value) => Results.Json(value, Options);
    internal static JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, Options);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(IReadOnlyList<ModuleContracts.GitWorkspaces.GitWorktreeListEntry>))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(PluginReceipt))]
[JsonSerializable(typeof(Create))]
[JsonSerializable(typeof(Remove))]
[JsonSerializable(typeof(CancelRemoval))]
[JsonSerializable(typeof(OpenCatalogFolder))]
[JsonSerializable(typeof(RemovalDecision))]
[JsonSerializable(typeof(CancelRecovery))]
[JsonSerializable(typeof(RecoverCreation))]
[JsonSerializable(typeof(CreateWithAi))]
[JsonSerializable(typeof(List<CreationJob>))]
[JsonSerializable(typeof(CreationJobView))]
[JsonSerializable(typeof(CancelCreationJob))]
[JsonSerializable(typeof(UiCreationTrack))]
[JsonSerializable(typeof(UiCreationTracking))]
[JsonSerializable(typeof(SaveArchiveSettings))]
[JsonSerializable(typeof(ArchiveSettingsValue))]
[JsonSerializable(typeof(ArchiveDeleteResult))]
[JsonSerializable(typeof(DirectoryUsersResult))]
[JsonSerializable(typeof(GitLockView))]
[JsonSerializable(typeof(ClearGitLock))]
[JsonSerializable(typeof(ProcessStopIntent))]
[JsonSerializable(typeof(ProcessStopView))]
[JsonSerializable(typeof(RequestProcessStop))]
[JsonSerializable(typeof(List<QueuedRemoval>))]
[JsonSerializable(typeof(IReadOnlyList<RemovalQueueItem>))]
[JsonSerializable(typeof(UnavailableSnapshot))]
[JsonSerializable(typeof(ArchivedEntry))]
[JsonSerializable(typeof(IReadOnlyList<ArchivedEntry>))]
[JsonSerializable(typeof(AiWorktreeCreation.Snapshot))]
[JsonSerializable(typeof(AiWorktreeCreation.Branch[]))]
[JsonSerializable(typeof(AiWorktreeCreation.Rule[]))]
[JsonSerializable(typeof(List<AiWorktreeCreation.Turn>))]
[JsonSerializable(typeof(WorktreeArchives.StagedPatch))]
[JsonSerializable(typeof(ArchivedEntry[]))]
[JsonSerializable(typeof(ArchiveCommand))]
[JsonSerializable(typeof(ArchiveActionRequest))]
[JsonSerializable(typeof(ResumeArchivedRemoval))]
[JsonSerializable(typeof(ArchiveBranchHistory))]
[JsonSerializable(typeof(CreateWorktreeArchive))]
internal partial class WorktreeJsonContext : JsonSerializerContext;
