using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TodoGraph.Domain.Processes;

/// <summary>One stage-owned obligation. Its source/version is the containing stage definition/snapshot.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProcessStageRule(string Id, string Instruction);

public static class ProcessStageRules
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public static IReadOnlyList<ProcessStageRule> Copy(IEnumerable<ProcessStageRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var copy = rules.Take(101).ToArray();
        if (copy.Length > 100 || copy.Any(rule => rule is null || !Regex.IsMatch(rule.Id ?? "", "^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$") ||
                string.IsNullOrWhiteSpace(rule.Instruction) || rule.Instruction.Length > 16000) ||
            copy.Select(rule => rule.Id).Distinct(StringComparer.Ordinal).Count() != copy.Length)
            throw new ArgumentException("Этап может содержать до 100 правил с уникальными постоянными ID и непустыми инструкциями до 16000 символов.", nameof(rules));
        return Array.AsReadOnly(copy);
    }

    // NULL is the historical unconfigured representation; [] has the same semantics, not a review approval.
    public static string? ToJson(IReadOnlyList<ProcessStageRule> rules) => rules.Count == 0 ? null : JsonSerializer.Serialize(rules, Json);
    public static IReadOnlyList<ProcessStageRule> FromJson(string? text) => text is null ? Copy([])
        : Copy(JsonSerializer.Deserialize<ProcessStageRule[]>(text, Json) ?? throw new JsonException("Отсутствует список правил этапа."));
}
