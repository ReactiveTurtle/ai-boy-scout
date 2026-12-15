using System.Text.Json;
using System.Text.Json.Serialization;

namespace TodoGraph.Api.StageAutomation;

public sealed record StageScript(Guid Id, string Title, string Command, int TimeoutSeconds);
public sealed record StageScriptBinding(Guid ScriptId, Guid ProcessId, Guid StageId, string Phase);
public sealed record StageAutomationDefinition(StageScript[] Scripts, StageScriptBinding[] Bindings)
{
    public static readonly StageAutomationDefinition Empty = new([], []);
    public void Validate()
    {
        if (Scripts is null || Bindings is null || Scripts.Length > 32 || Bindings.Length > 256)
            throw new ArgumentException("Допустимы до 32 скриптов и 256 привязок.");
        if (Scripts.Any(script => script is null || script.Id == Guid.Empty || string.IsNullOrWhiteSpace(script.Title) || script.Title.Length > 200 ||
            string.IsNullOrWhiteSpace(script.Command) || script.Command.Length > 8000 || script.TimeoutSeconds is < 0 or > 86400) ||
            Scripts.Select(script => script.Id).Distinct().Count() != Scripts.Length)
            throw new ArgumentException("Скрипту нужны уникальный ID, название до 200 символов, команда до 8000 символов и таймаут 0–86400 секунд (0 — без ограничения).");
        if (Bindings.Any(binding => binding is null || binding.ProcessId == Guid.Empty || binding.StageId == Guid.Empty ||
            binding.Phase is not ("Before" or "After") || !Scripts.Any(script => script.Id == binding.ScriptId)) || Bindings.Distinct().Count() != Bindings.Length)
            throw new ArgumentException("Привязке нужны существующий скрипт, процесс, этап и момент Before/After; дубли запрещены.");
    }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
}

public sealed record SaveStageAutomation(long ExpectedRevision, StageAutomationDefinition Definition);
public sealed record StageAutomationView(long Revision, StageAutomationDefinition Definition);
public sealed record StageAutomationPlan(StageScript[] Before, StageScript[] After, bool Historical);
