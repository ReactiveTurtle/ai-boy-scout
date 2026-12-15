using System.Text.Json;
using System.Text.Json.Serialization;
using ModuleContracts.Applications;

namespace TodoGraph.Api.Applications;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RunWorktreeComponentAction(string Directory, string Component, string ActionId, string ExpectedContract,
    Guid OperationId, string ExpectedProfileVersion, long ExpectedBindingRevision);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CancelWorktreeComponentAction(string Directory, Guid OperationId);
public sealed record ApplicationComponentActionView(string Id, string Title, string Description, string Contract,
    bool CanRun, string? DisabledReason, ApplicationComponentActionOperation? Operation);
public sealed record ApplicationComponentActionOperation(Guid OperationId, string Component, string ActionId, string Contract, string State,
    DateTimeOffset UpdatedAt, int? ExitCode, string[] Output, string? Error, bool CanCancel)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTimeOffset? StartedAt { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTimeOffset? CompletedAt { get; init; }
}

internal sealed record ApplicationComponentActionResult(string State, int? ExitCode, string[] Output, string? Error)
{
    internal const string Prefix = "[component-action-result] ";
    internal string Audit() => Prefix + JsonSerializer.Serialize(this);
    internal static ApplicationComponentActionResult? Read(ApplicationLaunchAttempt attempt)
    {
        if (attempt.Intent.Action is null || attempt.State is not ("Completed" or "Cancelled") || attempt.Error is null) return null;
        if (!attempt.Error.StartsWith(Prefix, StringComparison.Ordinal)) throw new IOException("Результат действия повреждён; повтор запрещён.");
        var result = JsonSerializer.Deserialize<ApplicationComponentActionResult>(attempt.Error[Prefix.Length..]);
        if (result is null || result.State is not ("Succeeded" or "Failed" or "Cancelled") || result.Output is null || result.Output.Length > 40 ||
            result.Output.Any(line => line is null || line.Length > 2000) || result.Error?.Length > 4000)
            throw new IOException("Результат действия не подтверждён; повтор запрещён.");
        return result;
    }
}
