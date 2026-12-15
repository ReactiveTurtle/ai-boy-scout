using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TodoGraph.Domain.Processes;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StageInputKind { Text, Multiline, Checkbox }
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StageRouting { Conditions, OutgoingCount }
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StageRouteSelection { Manual }
public sealed record StageTransition(string Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Label, Guid? TargetStageId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? RequiresCompletion = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Condition { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? RequiresApproval { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? BeforeTargetInstructions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? AfterSourceInstructions { get; init; }
}
public sealed record StageInputField(string Id, string Label, StageInputKind Kind, bool Required);
public sealed record StageUserAction(string Id, string Label, bool IsApproval,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ArtifactDocumentType? FeedbackDocumentType = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ApprovalTransitionId { get; init; }
}
public sealed record StageDecision(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Passed, string Reason, string? TransitionId);
public sealed record SubmittedStageAction(string ActionId, bool IsApproval, IReadOnlyDictionary<string, string> Values, IReadOnlyList<Guid> ArtifactIds);

public sealed class ProcessStageWorkflow
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public ProcessStageWorkflow(IReadOnlyList<StageTransition> transitions, IReadOnlyList<StageInputField> fields,
        IReadOnlyList<StageUserAction> actions, bool? requiresApproval, StageRouting? routing = null, StageRouteSelection? selection = null)
    {
        ArgumentNullException.ThrowIfNull(transitions);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(actions);
        if (transitions.Any(item => item is null) || fields.Any(item => item is null) || actions.Any(item => item is null))
            throw new ArgumentException("Workflow entries cannot be null.");
        if (transitions.Count is < 1 or > 64 || fields.Count > 32 || actions.Count > 16)
            throw new ArgumentException("Configure 1–64 transitions, at most 32 fields and 16 actions.");
        Validate(transitions.Select(item => (item.Id, item.Label)), routing != StageRouting.OutgoingCount);
        Validate(fields.Select(item => (item.Id, (string?)item.Label)));
        Validate(actions.Select(item => (item.Id, (string?)item.Label)));
        foreach (var route in transitions)
        {
            ProcessStage.ValidateOptionalInstructions(route.BeforeTargetInstructions);
            ProcessStage.ValidateOptionalInstructions(route.AfterSourceInstructions);
            if ((route.BeforeTargetInstructions is not null || route.AfterSourceInstructions is not null) && routing != StageRouting.OutgoingCount)
                throw new ArgumentException("Промпты связи задаются только в явно выбранном формате OutgoingCount.");
            if (route.BeforeTargetInstructions is not null && route.TargetStageId is null)
                throw new ArgumentException("Инструкция перед целевым этапом требует целевой этап, не завершение процесса.");
        }
        if (actions.Any(item => item.FeedbackDocumentType is { } purpose &&
            (item.IsApproval || purpose is not (ArtifactDocumentType.Requirements or ArtifactDocumentType.EngineeringDecisions))))
            throw new ArgumentException("Only a non-approving feedback action may collect remarks on a main document.");
        if (fields.Any(item => !Enum.IsDefined(item.Kind))) throw new ArgumentException("Unknown input field kind.");
        if (routing is not null && !Enum.IsDefined(routing.Value)) throw new ArgumentException("Unknown workflow routing format.");
        if (selection is not null && (selection != StageRouteSelection.Manual || routing is null))
            throw new ArgumentException("Manual selection requires independent route conditions.");
        if (selection == StageRouteSelection.Manual && transitions.Count > 32)
            throw new ArgumentException("Ручной выбор через AInbox допускает не более 32 исходящих связей. Автоматические этапы поддерживают до 64.");
        if (selection == StageRouteSelection.Manual && transitions.Any(route => route.Label?.Any(char.IsControl) == true ||
            System.Text.Encoding.UTF8.GetByteCount(route.Condition ?? "") > 16000))
            throw new ArgumentException("Для ручного выбора названия связей должны быть однострочными, условия — не более 16000 байт UTF-8 (лимит API AInbox).");
        if (routing is not null)
        {
            if (requiresApproval is not null || transitions.Any(item => item.RequiresCompletion is not null ||
                item.RequiresApproval is null))
                throw new ArgumentException("Independent routes need requiresApproval, without legacy completion flags or a stage-wide approval gate.");
            if (routing == StageRouting.OutgoingCount && transitions.Any(item => item.Label is not null))
                throw new ArgumentException("OutgoingCount routes have no transition labels. Their meaning is their condition.");
            if (routing == StageRouting.OutgoingCount && transitions.Count == 1)
            {
                if (transitions[0].Condition is not null)
                    throw new ArgumentException("A single OutgoingCount route is unconditional; omit its condition.");
            }
            else if (transitions.Any(item => string.IsNullOrWhiteSpace(item.Condition) || item.Condition.Length > 8000))
                throw new ArgumentException("Every conditional route needs its own non-empty condition (up to 8000 characters), including the first when adding a second route.");
            if (actions.Any(action => action.IsApproval
                    ? action.ApprovalTransitionId is null || !transitions.Any(route => route.Id == action.ApprovalTransitionId && route.RequiresApproval == true)
                    : action.ApprovalTransitionId is not null) ||
                transitions.Any(route => route.RequiresApproval == true && !actions.Any(action => action.IsApproval && action.ApprovalTransitionId == route.Id)))
                throw new ArgumentException("Each route approval must address an existing approval-required transition, and each such transition needs its own approval action.");
        }
        else if (transitions.Any(item => item.Condition is not null || item.RequiresApproval is not null) ||
            actions.Any(action => action.ApprovalTransitionId is not null))
            throw new ArgumentException("Legacy workflow fields cannot be mixed with independent route conditions or route approvals.");
        if (requiresApproval == true && !actions.Any(item => item.IsApproval))
            throw new ArgumentException("An approval gate needs an explicit approval action.");
        if (fields.Count > 0 && actions.Count == 0)
            throw new ArgumentException("Configured input fields need at least one user action.");
        // Before the discriminator existed, omitted boolean JSON fields decoded
        // as false. Keep that default only for the legacy format.
        Transitions = Array.AsReadOnly((routing is null
            ? transitions.Select(route => route with { RequiresCompletion = route.RequiresCompletion ?? false })
            : transitions).ToArray());
        Fields = Array.AsReadOnly(fields.ToArray());
        Actions = Array.AsReadOnly(actions.ToArray());
        RequiresApproval = routing is null ? requiresApproval ?? false : requiresApproval;
        Routing = routing;
        Selection = selection;
    }
    public IReadOnlyList<StageTransition> Transitions { get; }
    public IReadOnlyList<StageInputField> Fields { get; }
    public IReadOnlyList<StageUserAction> Actions { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? RequiresApproval { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public StageRouting? Routing { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public StageRouteSelection? Selection { get; }
    public string ToJson() => JsonSerializer.Serialize(this, Options);
    public static ProcessStageWorkflow? FromJson(string? json) => json is null ? null
        : JsonSerializer.Deserialize<ProcessStageWorkflow>(json, Options) ?? throw new ArgumentException("Workflow content is missing.");
    private static void Validate(IEnumerable<(string Id, string? Label)> items, bool requireLabel = true)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, label) in items)
            if (id is null || !Regex.IsMatch(id, "^[a-z][a-z0-9_-]{0,63}$") || !ids.Add(id) ||
                requireLabel && (string.IsNullOrWhiteSpace(label) || label.Length > 200))
                throw new ArgumentException("Use unique lowercase action/field/transition IDs and non-empty labels (up to 200 characters).");
    }
}
