using System.Text.Json.Nodes;

internal static class ResearchFlowChecks
{
    public static async Task PrepareAsync(string directory, GitLabFixture gitlab, CancellationToken token)
    {
        gitlab.DiscussionLimit = 3;
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        await File.WriteAllTextAsync(Path.Combine(directory, "models/old.ts"), "export const old = { aroundClockRates: [], intervals: [] };\n", token);
        await WorktreeFixture.Git(directory, token, "add", "--", "models/old.ts"); await WorktreeFixture.Git(directory, token, "commit", "-m", "original state separation");
        await WorktreeFixture.Git(directory, token, "mv", "models/old.ts", "models/current.ts"); await WorktreeFixture.Git(directory, token, "commit", "-m", "move state model");
        await File.WriteAllTextAsync(Path.Combine(directory, "models/current.ts"), "export const replacement = { aroundClockRates: [], intervals: [], stagedMarker: true };\n", token);
        await WorktreeFixture.Git(directory, token, "add", "--", "models/current.ts");
        await File.AppendAllTextAsync(Path.Combine(directory, "models/current.ts"), "// workingMarker\n", token);
        gitlab.CodeFiles[new string('a', 40) + ":models/published.ts"] = "export const published = { aroundClockRates: [], intervals: [] };\n";
        for (var i = 0; i < 105; i++) gitlab.CodeFiles[new string('a', 40) + $":models/page-{i:000}.ts"] = "// paginated fixture\n";
    }
    public static async Task ExerciseAsync(ReviewWire wire, ReviewWire.Chat chat, CancellationToken token)
    {
        JsonObject Args(string op, string side = "head", string path = "", string query = "", int offset = 0) => new() { ["operation"] = op, ["revision"] = side, ["path"] = path, ["query"] = query, ["offset"] = offset };
        async Task<JsonNode> Read(JsonObject args)
        {
            var started = System.Diagnostics.Stopwatch.StartNew(); Console.WriteLine("Research fixture: " + args.ToJsonString());
            var reply = await wire.ToolAsync(chat, args, token); Check(reply["isError"]?.GetValue<bool>() == false, reply.ToJsonString());
            Console.WriteLine("Research fixture: completed in " + started.ElapsedMilliseconds + "ms");
            return JsonNode.Parse(reply["content"]![0]!["text"]!.GetValue<string>())!;
        }
        async Task Denied(JsonObject args, string? caller = null, string name = "repository")
        { var reply = await wire.ToolAsync(chat, args, token, caller, name); Check(reply["isError"]?.GetValue<bool>() == true, "Unsafe research request succeeded: " + args); }
        var missing = await Read(Args("read", path: "models/old.ts")); Check(missing["result"]!["state"]!.GetValue<string>() == "Missing", "Old path was not absent");
        var found = await Read(Args("search", path: "models/", query: "aroundClockRates"));
        Check(found.ToJsonString().Contains("models/current.ts"), "Symbol relocation was not found");
        Check((await Read(Args("read", "index", "models/current.ts"))).ToJsonString().Contains("stagedMarker"), "Index side lost");
        Check((await Read(Args("read", "working", "models/current.ts"))).ToJsonString().Contains("workingMarker"), "Working side lost");
        Check(!(await Read(Args("read", "head", "models/current.ts"))).ToJsonString().Contains("workingMarker"), "Working data leaked into HEAD");
        var history = await Read(Args("history", path: "models/current.ts")); Check(history.ToJsonString().Contains("models/old.ts"), "Rename history missing");
        Check((await Read(Args("diff", "working", "models/current.ts"))).ToJsonString().Contains("workingMarker"), "Working diff missing");
        var published = await Read(Args("files", "published", "models/"));
        Check(published["result"]!["nextOffset"]!.GetValue<int>() == 100, "Remote tree pagination lost");
        var rest = await Read(Args("files", "published", "models/", offset: 100)); Check(rest.ToJsonString().Contains("published.ts"), "Published replacement file was not found");
        var remote = await Read(Args("read", "published", "models/published.ts")); Check(remote.ToJsonString().Contains("aroundClockRates") && remote["side"]!.GetValue<string>() == "published", "Published file fallback not pinned");
        await Denied(Args("commit")); await Denied(Args("read", path: "../outside.ts")); await Denied(Args("read", path: ".git/config"));
        await Denied(Args("read", "HEAD; whoami", "models/current.ts")); await Denied(Args("read", new string('f', 40), "models/current.ts"));
        var extra = Args("files"); extra["command"] = "git push"; await Denied(extra);
        await Denied(Args("files"), "ses_foreign"); await Denied(Args("files"), name: "shell");
        // Actual permission/project changes intentionally stop the polling run;
        // they are covered by the separate guard/restart suite, not transiently
        // toggled underneath this successful concurrent research scenario.
        Check(chat.Instructions!.Contains("Never ask the human to grep") && chat.Instructions.Contains("direct Russian answer"), "Research/direct-answer policy missing");
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
