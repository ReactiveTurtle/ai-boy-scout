using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.StageAutomation;

public static class StageScriptsDraftPolicy
{
    private static readonly JsonSerializerOptions Json = new(StageAutomationDefinition.Json)
    { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    public static string Write(StageAutomationDefinition definition) => JsonSerializer.Serialize(definition, Json);
    public static string Hash(string source) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
    public static bool IsActive(string status) => status is "DraftQueued" or "Editing" or "Reporting" or "Ready";

    public static async Task<StageAutomationDefinition> ValidateAsync(TodoGraphDbContext db, Guid processId,
        string baseSource, string candidate, CancellationToken token)
    {
        var original = StageAutomationStore.ReadDefinition(baseSource);
        var definition = StageAutomationStore.ReadDefinition(candidate);
        if (!original.Bindings.Where(binding => binding.ProcessId != processId).SequenceEqual(definition.Bindings.Where(binding => binding.ProcessId != processId)))
            throw new ArgumentException("Привязки других процессов нельзя менять в этом задании.");
        var shared = original.Bindings.Where(binding => binding.ProcessId != processId).Select(binding => binding.ScriptId).ToHashSet();
        foreach (var script in original.Scripts.Where(script => shared.Contains(script.Id)))
            if (definition.Scripts.SingleOrDefault(item => item.Id == script.Id) != script)
                throw new ArgumentException("Скрипт используется другим процессом. Сохраните его и создайте отдельный скрипт для текущего процесса.");
        var stages = await db.Processes.Where(process => process.Id == processId).SelectMany(process => process.Blocks)
            .SelectMany(block => block.Stages).Select(stage => stage.Id).ToArrayAsync(token);
        if (definition.Bindings.Any(binding => binding.ProcessId == processId && !stages.Contains(binding.StageId)))
            throw new ArgumentException("Привязка не принадлежит этапам текущего процесса.");
        return definition;
    }
}
