using System.Text;
using System.Text.Json;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Infrastructure.Persistence.Entities;

static class OversizedResponseReplay
{
    public static async Task RunAsync(string[] args)
    {
        var bindings = JsonSerializer.Deserialize<TaskAnalysisPassRecord>(await File.ReadAllTextAsync(args[1]))!;
        var raw = await File.ReadAllTextAsync(args[2]);
        var answer = TaskAnalysisPacketAgent.ParseAnswer(raw, true);
        if (bindings.Id != 543 || bindings.AnalysisId != 7 || bindings.Attempt != 1 || bindings.Status != "Interrupted" ||
            answer.Conclusion.Length != 8460 || answer.BlockedReason != null || answer.OriginalAnswer != raw) throw new Exception("Real rejected packet543 shape changed.");
        if (TaskAnalysisOutputRepair.Hash(raw) != "83E611AE27058329E0BF0D8407B6ED6827179F0485584B726E59B0B7C3F8E2E9")
            throw new Exception("Real original UTF-8 bytes differ; do not replay an OEM-decoded CLI copy.");
        bindings.OriginalAnswer = raw; bindings.OriginalAnswerAttempt = 0;
        bindings.OutputRepairInputJson = TaskAnalysisOutputRepair.Input(bindings); TaskAnalysisOutputRepair.DemandPinnedInput(bindings);
        using var input = JsonDocument.Parse(bindings.OutputRepairInputJson);
        if (input.RootElement.GetProperty("originalMessageId").GetString() != "msg_analysis_packet_7_543_0" ||
            input.RootElement.TryGetProperty("content", out _) || input.RootElement.GetProperty("originalAnswerSha256").GetString() != TaskAnalysisOutputRepair.Hash(raw))
            throw new Exception("Real original/bindings were not pinned independently of raw evidence.");
        var result = new { status = "PASS", analysisId = 7, passId = 543, originalAttempt = 0, conclusionCharacters = answer.Conclusion.Length,
            sourceBindings = input.RootElement.GetProperty("sourceBindings").GetArrayLength(), originalSha256 = TaskAnalysisOutputRepair.Hash(raw),
            repairInputBytes = Encoding.UTF8.GetByteCount(bindings.OutputRepairInputJson), modelCalls = 0, liveWrites = 0,
            limitation = "Actual saved original and packet bindings only; no live compaction quality claim." };
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(args[1])!, "real-response-replay-result.json"), JsonSerializer.Serialize(result));
        Console.WriteLine(JsonSerializer.Serialize(result));
    }
}
