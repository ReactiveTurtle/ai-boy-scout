using System.Text.Json;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class ReleaseDateChecks
{
    internal static void Run()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var legacy = new PluginManifest("fixture-release", "Fixture", "1.0.0", 1, null, []);
        if (legacy.ReleasedAt is not null || JsonSerializer.Serialize(legacy, options).Contains("releasedAt")) throw new Exception("Legacy release date fabricated.");
        foreach (var date in new[] { "2026-12-14T09:30:00Z", "2026-12-14T09:30:00+00:00", "2026-12-14T09:30:00.1234567Z" })
        {
            var json = "{\"id\":\"fixture-release\",\"name\":\"Fixture\",\"version\":\"1.1.0\",\"apiVersion\":1,\"contributions\":[],\"releasedAt\":" + JsonSerializer.Serialize(date) + "}";
            PluginPublicApiDeclaration.ValidateManifest(json);
            var manifest = JsonSerializer.Deserialize<PluginManifest>(json, options)!;
            if (manifest.ReleasedAt is null || manifest.ReleasedAt.Value.Offset != TimeSpan.Zero) throw new Exception("Date did not reach typed manifest.");
            PluginPublicApiDeclaration.ValidateManifest(JsonSerializer.Serialize(manifest, options));
        }
        PluginPublicApiDeclaration.ValidateManifest("{\"releasedAt\":null}");
        foreach (var value in new[] { "true", "123", "{}", "[]", "\"\"", "\"2026-12-14\"", "\"2026-12-14T09:30:00\"", "\"2026-12-14T09:30:00+03:00\"", "\"2026-02-30T09:30:00Z\"", "\"2026-12-14T09:30:00.12345678Z\"" })
            Reject("{\"releasedAt\":" + value + "}");
        Reject("{\"ReleasedAt\":\"2026-12-14T09:30:00Z\"}");
        Reject("{\"releasedAt\":null,\"releasedAt\":null}");
        Console.WriteLine("PASS per-version releasedAt metadata: legacy unknown, UTC timestamp syntax/bounds, typed round-trip, invalid/case/duplicate rejection. No timestamps from install/mtime.");
    }
    private static void Reject(string json)
    {
        try { PluginPublicApiDeclaration.ValidateManifest(json); }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or JsonException) { return; }
        throw new Exception("Malformed releasedAt accepted: " + json);
    }
}
