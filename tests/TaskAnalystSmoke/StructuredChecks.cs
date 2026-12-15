using System.Text;
using System.Text.Json.Nodes;

static class StructuredChecks
{
    public static async Task<string> RunAsync(Peer peer, string session, CancellationToken ct)
    {
        var files = Wire.Payload(await peer.Tool("analysis_files", new() { ["after"] = 0 }, session, ct))["files"]!.AsArray();
        var taskFile = files.Single(file => file?["path"]?.GetValue<string>() == "todograph.json")!;
        var taskAlias = taskFile["fileId"]!.GetValue<int>();
        JsonObject Args(int alias, string section, string execution = "", int index = 0, int offset = 0, int length = 16384) =>
            new() { ["fileId"] = alias, ["section"] = section, ["executionId"] = execution, ["index"] = index, ["offset"] = offset, ["length"] = length };
        var firstEntry = Wire.Payload(await peer.Tool("analysis_entries", Args(taskAlias, "executions"), session, ct));
        Check(firstEntry["sha256"]!.GetValue<string>() == taskFile["sha256"]!.GetValue<string>(), "Entries pin original file SHA");
        var entry = firstEntry["page"]!["entry"]!;
        var execution = JsonNode.Parse(entry["text"]!.GetValue<string>())!;
        var executionId = execution["id"]!.GetValue<string>();
        var filtered = Wire.Payload(await peer.Tool("analysis_entries", Args(taskAlias, "executions", executionId), session, ct));
        Check(filtered["page"]!["next"] is null && filtered["page"]!["entry"]!["sourcePointer"]!.GetValue<string>().StartsWith("/executions/"),
            "Execution filtering preserves original JSON array index");
        foreach (var section in new[] { "definitions", "artifacts", "logs" })
        {
            var page = Wire.Payload(await peer.Tool("analysis_entries", Args(taskAlias, section, executionId), session, ct));
            if (section == "definitions") Check(page["page"]!["entry"] is not null, "Definition joined by exact run and stage");
        }
        var transcript = files.Single(file => file?["path"]?.GetValue<string>() == $"sessions/{execution["openCodeSessionId"]}/transcript.json")!;
        var transcriptId = transcript["fileId"]!.GetValue<int>();
        var complete = new StringBuilder(); var position = 0; string? pointer = null; var parts = 0;
        while (true)
        {
            var fragment = Wire.Payload(await peer.Tool("analysis_entries", Args(transcriptId, "messages", offset: position), session, ct));
            var record = fragment["page"]!["entry"]!;
            pointer ??= record["sourcePointer"]!.GetValue<string>();
            Check(pointer == record["sourcePointer"]!.GetValue<string>() && record["text"]!.GetValue<string>().Length <= 16384,
                "Large record fragments keep original pointer and bounded output");
            complete.Append(record["text"]!.GetValue<string>()); parts++;
            var next = fragment["page"]!["next"];
            if (next is null) break;
            Check(next["index"]!.GetValue<int>() == 0, "Single-message fixture resumes inside the same record");
            position = next["offset"]!.GetValue<int>();
        }
        var message = JsonNode.Parse(complete.ToString())!;
        Check(parts > 1 && message["id"]!.GetValue<string>().StartsWith("msg_") && pointer == "/data/messages/0", "Full message without silent truncation");
        Check(message["parts"]![0]!["text"]!.GetValue<string>().Contains("\nAFTER_INLINE_IMAGE keep this evidence."),
            "Text on the line after a padded data URI must not be swallowed as base64");
        Check(!complete.ToString().Contains(Source.InlinePayload) && complete.ToString().Contains("inline-base64 omitted") &&
            complete.ToString().Contains("stringOffset=") && complete.ToString().Contains("mediaType=image/png") && complete.ToString().Contains("original retained"),
            "Inline image replaced by a precise original-string reference");
        var raw = Wire.Payload(await peer.Tool("analysis_read", new() { ["fileId"] = transcriptId, ["offset"] = 0, ["length"] = 16384 }, session, ct));
        Check(raw["text"]!.GetValue<string>().Contains(Source.InlinePayload), "Original raw image bytes remain accessible and unchanged");
        foreach (var arguments in new[] { Args(taskAlias, "executions", Guid.NewGuid().ToString()), Args(taskAlias, "../secrets"),
            Args(99999, "executions"), Args(taskAlias, "executions", index: -1), Args(taskAlias, "executions", length: 16385),
            Args(transcriptId, "messages", executionId), Args(taskAlias, "executions", index: int.MaxValue) })
            Check((await peer.Tool("analysis_entries", arguments, session, ct))["isError"]!.GetValue<bool>(), "Invalid/foreign entries selection rejected");
        Check((await peer.Tool("analysis_entries", Args(taskAlias, "executions"), "ses_foreign", ct))["isError"]!.GetValue<bool>(), "Entries enforce native caller");
        var extra = Args(taskAlias, "executions"); extra["path"] = "../secret";
        Check((await peer.Tool("analysis_entries", extra, session, ct))["isError"]!.GetValue<bool>(), "No arbitrary path input");
        var unknownSchema = files.First(file => file?["path"]?.GetValue<string>().Contains("ses_archived_") == true)!["fileId"]!.GetValue<int>();
        Check((await peer.Tool("analysis_entries", Args(unknownSchema, "messages"), session, ct))["isError"]!.GetValue<bool>(),
            "Unknown transcript schema is an explicit error, never an empty history");
        var receipts = Wire.Payload(await peer.Tool("analysis_files", new() { ["after"] = 0 }, session, ct))["files"]!.AsArray();
        Check(receipts.Single(file => file?["fileId"]?.GetValue<int>() == taskAlias)!["readThrough"]!.GetValue<int>() == 0,
            "Structured execution view never fabricates raw coverage");
        Check((await peer.Tool("analysis_review", new() { ["fileId"] = taskAlias, ["status"] = "Reviewed", ["note"] = "Только выборка" }, session, ct))["isError"]!.GetValue<bool>(),
            "Structured selection cannot mark the source file Reviewed");
        return "# Частичный адресный разбор\nПрочитано одно исполнение; полный аудит не выполнен.";
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
