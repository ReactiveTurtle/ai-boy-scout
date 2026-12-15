using System.Text.Json;
using System.Text.Json.Serialization;
using TodoGraph.Api.OpenCode;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Api.Vk;

internal sealed record VkRequestSnapshot(OpenCodeInboxItem Item, Guid? ExecutionId, Guid? InteractionId,
    Guid[] ArtifactIds, string[] ArtifactNames, ProcessStageWorkflow? Workflow)
{
    public StageInboxForm? Form { get; init; }
    [JsonIgnore] public StageInboxForm? EffectiveForm => Form ?? (Workflow is { } workflow ? StageInboxForm.FromWorkflow(workflow) : null);
}

internal sealed class VkReplyDraft
{
    public int Step { get; set; }
    public int Page { get; set; }
    public int Revision { get; set; }
    public List<string[]> Answers { get; set; } = [];
    public List<string> Selected { get; set; } = [];
    public Dictionary<string, string> Values { get; set; } = [];
    public List<VkPromptDraft> Prompts { get; set; } = [];
    public string? ResolutionStatus { get; set; }
    public string? ResolutionText { get; set; }
    public string? ActionId { get; set; }
}

internal sealed class VkPromptDraft
{
    // VK conversation_message_id (cmid), never the account-global message ID.
    public long MessageId { get; set; }
    public int Step { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? Answer { get; set; }
    public string? SyncedText { get; set; }
    public bool Uneditable { get; set; }
    public bool Replaced { get; set; }
}

internal static class VkReplyJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)!;
}
