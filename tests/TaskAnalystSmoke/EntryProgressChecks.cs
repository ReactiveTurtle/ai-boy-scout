using System.Text.Json.Nodes;

static class EntryProgressChecks
{
    private const string Note = "Fixture: в исходной записи assistant сохранён текст Historical DATA. Это техническое доказательство read/review границы, не оценка работы модели; изображения визуально не проверены.";
    private static JsonObject Read(int id, int offset, int length = 16384) => new() { ["fileId"] = id, ["section"] = "messages", ["executionId"] = "",
        ["index"] = 0, ["offset"] = offset, ["length"] = length };
    private static JsonObject Progress(int id, int after = -1) => new() { ["fileId"] = id, ["section"] = "messages", ["after"] = after };
    private static JsonObject Review(int id, string status = "Reviewed", string note = Note) => new() { ["fileId"] = id, ["section"] = "messages", ["index"] = 0,
        ["status"] = status, ["note"] = note };

    public static async Task<string> BeginAsync(Peer peer, string session, CancellationTokenSource host, CancellationToken token)
    {
        var id = await Alias(peer, session, token);
        Check(Wire.Payload(await peer.Tool("analysis_progress", Progress(id), session, token))["entries"]!.AsArray().Count == 0,
            "Historical aliases start with unknown entry progress, not invented Reviewed");
        var first = Wire.Payload(await peer.Tool("analysis_entries", Read(id, 0, 100), session, token));
        Check(first["progress"]!["readThrough"]!.GetValue<int>() == 100 && first["progress"]!["reviewStatus"]!.GetValue<string>() == "Pending",
            "Issuing a fragment persists only contiguous read progress");
        var total = first["page"]!["entry"]!["totalCharacters"]!.GetValue<int>();
        Wire.Payload(await peer.Tool("analysis_entries", Read(id, total - 1, 1), session, token));
        var saved = Wire.Payload(await peer.Tool("analysis_progress", Progress(id), session, token))["entries"]![0]!;
        Check(saved["readThrough"]!.GetValue<int>() == 100, "Tail read never manufactures a full entry read receipt");
        foreach (var request in new[] { Review(id), Review(id, note: " "), Review(id, note: new string('x', 4001)), Review(999999) })
            Check((await peer.Tool("analysis_entry_review", request, session, token))["isError"]!.GetValue<bool>(), "Invalid/incomplete/foreign entry review denied");
        Check((await peer.Tool("analysis_progress", Progress(id), "ses_foreign", token))["isError"]!.GetValue<bool>() &&
            (await peer.Tool("analysis_entry_review", Review(id, "Blocked", "fixture"), "ses_foreign", token))["isError"]!.GetValue<bool>(),
            "New tools retain native caller boundary");
        Wire.Payload(await peer.Tool("analysis_entry_review", Review(id, "Blocked", "Fixture checkpoint: host interruption before the rest of the entry."), session, token));
        host.Cancel(); token.ThrowIfCancellationRequested(); return "never";
    }

    public static async Task<string> ResumeAsync(Peer peer, string session, CancellationToken token)
    {
        var id = await Alias(peer, session, token);
        var saved = Wire.Payload(await peer.Tool("analysis_progress", Progress(id), session, token))["entries"]![0]!;
        Check(saved["readThrough"]!.GetValue<int>() == 100 && saved["reviewStatus"]!.GetValue<string>() == "Blocked" &&
            saved["reviewNote"]!.GetValue<string>().Contains("host interruption"), "New host/tools returns exact saved checkpoint/note without repeating the text");
        var offset = saved["readThrough"]!.GetValue<int>(); var total = saved["characters"]!.GetValue<int>();
        while (offset < total)
            offset = Wire.Payload(await peer.Tool("analysis_entries", Read(id, offset), session, token))["page"]!["entry"]!["end"]!.GetValue<int>();
        Wire.Payload(await peer.Tool("analysis_entry_review", Review(id), session, token));
        var reviewed = Wire.Payload(await peer.Tool("analysis_progress", Progress(id), session, token))["entries"]![0]!;
        Check(reviewed["reviewStatus"]!.GetValue<string>() == "Reviewed" && reviewed["reviewNote"]!.GetValue<string>() == Note &&
            reviewed["representationSha256"]!.GetValue<string>() == saved["representationSha256"]!.GetValue<string>(),
            "Completed projection review and concrete conclusion are durably bound to the same representation");
        Check(Wire.Payload(await peer.Tool("analysis_progress", Progress(id, 0), session, token))["entries"]!.AsArray().Count == 0,
            "Progress index cursor excludes the already returned original record");
        var files = Wire.Payload(await peer.Tool("analysis_files", new() { ["after"] = 0 }, session, token))["files"]!.AsArray();
        Check(files.Single(file => file?["fileId"]?.GetValue<int>() == id)!["readThrough"]!.GetValue<int>() == 0,
            "Full entry review never advances raw whole-file reading");
        return "# Частичный отчёт\nОдно текстовое представление разобрано после восстановления; whole-file scope и изображения не проверены.";
    }

    private static async Task<int> Alias(Peer peer, string session, CancellationToken token) =>
        Wire.Payload(await peer.Tool("analysis_files", new() { ["after"] = 0 }, session, token))["files"]!.AsArray()
            .First(file => file?["path"]?.GetValue<string>().EndsWith("/transcript.json") == true && !file["path"]!.GetValue<string>().Contains("ses_archived_"))!["fileId"]!.GetValue<int>();
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
