using System.Text.Json;
using System.Text.Json.Serialization;

namespace TodoGraph.Domain.RuleReviews;

public sealed record StageRuleReport(Guid AttemptId, Guid CheckId, string RequirementKey, string InputsSha256,
    RuleCheckOutcome Outcome, string Summary, IReadOnlyList<RuleReviewEvidence> Evidence, IReadOnlyList<RuleReviewFinding> Findings);

public sealed class StageRuleReportException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Structural validation of one model opinion. Neither semantic proof nor stage-transition authority.</summary>
public static class StageRuleReports
{
    public const string ContractVersion = "stage-rule-report-validation-v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { PropertyNameCaseInsensitive = false, NumberHandling = JsonNumberHandling.Strict, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public static StageRuleReport Parse(string answer, Guid attemptId, Guid checkId, string requirementKey, string inputsSha256,
        IReadOnlyList<ReviewInputFile> files)
    {
        if (string.IsNullOrEmpty(answer) || answer.Length > 100000) throw Error("InvalidSize", "Ответ пуст или превышает лимит.");
        try
        {
            using var document = JsonDocument.Parse(answer, new JsonDocumentOptions { MaxDepth = 32 }); var root = document.RootElement;
            Shape(root, "attemptId", "checkId", "requirementKey", "inputsSha256", "outcome", "summary", "evidence", "findings");
            var kind = root.GetProperty("outcome");
            if (kind.ValueKind != JsonValueKind.String || !Enum.GetNames<RuleCheckOutcome>().Contains(kind.GetString(), StringComparer.Ordinal))
                throw Error("InvalidOutcome", "Нужен точный строковый исход установленного контракта.");
            var evidence = root.GetProperty("evidence"); var findings = root.GetProperty("findings");
            if (evidence.ValueKind != JsonValueKind.Array || findings.ValueKind != JsonValueKind.Array)
                throw Error("InvalidShape", "Evidence/findings должны быть обязательными массивами.");
            if (evidence.GetArrayLength() > 100 || findings.GetArrayLength() > 100) throw Error("InvalidSize", "Слишком много свидетельств или находок.");
            foreach (var item in evidence.EnumerateArray()) Shape(item, "path", "offset", "length");
            foreach (var item in findings.EnumerateArray())
            {
                Shape(item, "id", "description", "location"); Shape(item.GetProperty("location"), "path", "offset", "length");
            }
            var report = JsonSerializer.Deserialize<StageRuleReport>(answer, Json) ?? throw Error("InvalidShape", "Нет отчёта.");
            if (report.AttemptId != attemptId || report.CheckId != checkId || report.RequirementKey != requirementKey || report.InputsSha256 != inputsSha256)
                throw Error("ForeignIdentity", "Отчёт относится к другой попытке, правилу или входам.");
            if (!Text(report.Summary)) throw Error("InvalidSummary", "Нужен непустой ограниченный вывод.");
            if (report.Outcome != RuleCheckOutcome.Blocked && report.Evidence.Count == 0)
                throw Error("MissingEvidence", "Для этого исхода нужны конкретные свидетельства.");
            if ((report.Outcome == RuleCheckOutcome.Violation) != (report.Findings.Count > 0))
                throw Error("InvalidFindings", "Нарушение требует находок; другие исходы не могут их содержать.");
            var byPath = files.ToDictionary(file => file.Path, StringComparer.Ordinal);
            void Range(RuleReviewEvidence item)
            {
                if (item.Path is null || !byPath.TryGetValue(item.Path, out var file) || item.Offset < 0 || item.Length <= 0 ||
                    (long)item.Offset + item.Length > file.Content.Length)
                    throw Error("InvalidEvidenceRange", "Ссылка не попадает в предоставленный закреплённый текст.");
            }
            foreach (var item in report.Evidence) Range(item);
            var ids = new HashSet<Guid>();
            foreach (var finding in report.Findings)
            {
                if (finding.Id == Guid.Empty || !ids.Add(finding.Id) || !Text(finding.Description))
                    throw Error("InvalidFinding", "Находке нужны уникальный UUID и непустое ограниченное описание.");
                Range(finding.Location);
            }
            return report;
        }
        catch (JsonException) { throw Error("InvalidJson", "Типы полей или JSON отчёта не соответствуют контракту."); }
    }
    private static bool Text(string? text) => !string.IsNullOrWhiteSpace(text) && text.Length <= 16000;
    private static void Shape(JsonElement value, params string[] fields)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Error("InvalidShape", "Нужен объект установленной структуры.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in value.EnumerateObject())
        {
            if (!names.Add(property.Name)) throw Error("DuplicateField", "Повторяющееся поле отчёта.");
            if (!fields.Contains(property.Name, StringComparer.Ordinal)) throw Error("InvalidShape", "Постороннее поле или неверный регистр.");
        }
        if (names.Count != fields.Length) throw Error("InvalidShape", "Отсутствует обязательное поле отчёта.");
    }
    private static StageRuleReportException Error(string code, string text) => new(code, text);
}
