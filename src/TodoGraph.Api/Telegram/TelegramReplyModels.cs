using System.Text.Json;
using System.Text.Json.Serialization;
using TodoGraph.Api.OpenCode;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Api.Telegram;

public sealed record TelegramButton(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("callback_data")] string Data);
public sealed record TelegramKeyboard([property: JsonPropertyName("inline_keyboard")] TelegramButton[][] Rows);

internal sealed record TelegramRequestSnapshot(OpenCodeInboxItem Item, Guid? ExecutionId, Guid? InteractionId,
    Guid[] ArtifactIds, string[] ArtifactNames, ProcessStageWorkflow? Workflow)
{
    public StageInboxForm? Form { get; init; }
    [JsonIgnore] public StageInboxForm? EffectiveForm => Form ?? (Workflow is { } workflow ? StageInboxForm.FromWorkflow(workflow) : null);
}

internal sealed class TelegramReplyDraft
{
    public int Step { get; set; }
    public int Page { get; set; }
    public int Revision { get; set; }
    public List<string[]> Answers { get; set; } = [];
    public List<string> Selected { get; set; } = [];
    public Dictionary<string, string> Values { get; set; } = [];
    public List<TelegramPromptDraft> Prompts { get; set; } = [];
    public string? ResolutionStatus { get; set; }
    public string? ResolutionText { get; set; }
    public string? ActionId { get; set; }
}

internal sealed class TelegramPromptDraft
{
    public long MessageId { get; set; }
    public int Step { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? Answer { get; set; }
    public string? SyncedText { get; set; }
    public bool Uneditable { get; set; }
}

internal static class TelegramReplyJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)!;
}
