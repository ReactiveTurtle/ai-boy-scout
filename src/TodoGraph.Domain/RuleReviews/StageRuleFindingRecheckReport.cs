using System.Text.Json;
using System.Text.Json.Serialization;

namespace TodoGraph.Domain.RuleReviews;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StageRuleFindingRecheckOutcome { Resolved, StillPresent, Blocked }
public sealed record StageRuleFindingRecheckReport(Guid RecheckId, Guid ClaimId, Guid SourceAttemptId, Guid FindingId, string InputsSha256,
    StageRuleFindingRecheckOutcome Outcome, string Summary, IReadOnlyList<RuleReviewEvidence> Evidence);

/// <summary>One exact finding opinion, never a fix approval, runtime proof or full-rule report.</summary>
public static class StageRuleFindingRecheckReports
{
    public const string ContractVersion = "stage-rule-finding-recheck-report-v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { PropertyNameCaseInsensitive = false, NumberHandling = JsonNumberHandling.Strict, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    public static StageRuleFindingRecheckReport Parse(string answer, Guid recheckId, Guid claimId, Guid sourceAttemptId, Guid findingId,
        string inputsSha256, IReadOnlyList<ReviewInputFile> files)
    {
        if (string.IsNullOrEmpty(answer) || answer.Length > 100000) throw Error("InvalidSize", "Ответ пуст или превышает лимит.");
        try
        {
            using var document = JsonDocument.Parse(answer, new JsonDocumentOptions { MaxDepth = 32 }); var root = document.RootElement;
            Shape(root, "recheckId", "claimId", "sourceAttemptId", "findingId", "inputsSha256", "outcome", "summary", "evidence");
            var outcome = root.GetProperty("outcome");
            if (outcome.ValueKind != JsonValueKind.String || !Enum.GetNames<StageRuleFindingRecheckOutcome>().Contains(outcome.GetString(), StringComparer.Ordinal))
                throw Error("InvalidOutcome", "Нужен точный исход адресной перепроверки.");
            var evidence = root.GetProperty("evidence");
            if (evidence.ValueKind != JsonValueKind.Array) throw Error("InvalidShape", "Evidence должен быть массивом.");
            if (evidence.GetArrayLength() > 100) throw Error("InvalidSize", "Слишком много ссылок.");
            foreach (var item in evidence.EnumerateArray()) Shape(item, "path", "offset", "length");
            var report = JsonSerializer.Deserialize<StageRuleFindingRecheckReport>(answer, Json) ?? throw Error("InvalidShape", "Нет отчёта.");
            if (report.RecheckId == Guid.Empty || report.ClaimId == Guid.Empty || report.SourceAttemptId == Guid.Empty || report.FindingId == Guid.Empty ||
                report.RecheckId != recheckId || report.ClaimId != claimId || report.SourceAttemptId != sourceAttemptId || report.FindingId != findingId || report.InputsSha256 != inputsSha256)
                throw Error("ForeignIdentity", "Ответ относится к другой находке, заявлению или попытке.");
            if (string.IsNullOrWhiteSpace(report.Summary) || report.Summary.Length > 16000) throw Error("InvalidSummary", "Нужен ограниченный непустой вывод.");
            var byPath = files.ToDictionary(file => file.Path, StringComparer.Ordinal);
            foreach (var item in report.Evidence)
                if (item.Path is null || !byPath.TryGetValue(item.Path, out var file) || item.Offset < 0 || item.Length <= 0 || (long)item.Offset + item.Length > file.Content.Length)
                    throw Error("InvalidEvidenceRange", "Ссылка вне закреплённых материалов.");
            if (report.Outcome != StageRuleFindingRecheckOutcome.Blocked && !report.Evidence.Any(item =>
                item.Path == "target/materials/task-stage.json" || item.Path.StartsWith("target/files/", StringComparison.Ordinal)))
                throw Error("MissingTargetEvidence", "Для этого мнения нужна ссылка на свежие target материалы, не только на source или заявление.");
            return report;
        }
        catch (JsonException) { throw Error("InvalidJson", "JSON или типы полей не соответствуют контракту."); }
    }
    private static void Shape(JsonElement value, params string[] fields)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Error("InvalidShape", "Нужен объект установленной структуры.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in value.EnumerateObject())
        {
            if (!names.Add(property.Name)) throw Error("DuplicateField", "Повторяющееся поле.");
            if (!fields.Contains(property.Name, StringComparer.Ordinal)) throw Error("InvalidShape", "Постороннее поле или неверный регистр.");
        }
        if (names.Count != fields.Length) throw Error("InvalidShape", "Отсутствует обязательное поле.");
    }
    private static StageRuleReportException Error(string code, string message) => new(code, message);
}
