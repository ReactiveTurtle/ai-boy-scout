using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModuleContracts.Plugins;

internal static class CommitAllChecks
{
    public static async Task RunAsync(string output, string root, string directory, Guid projectId, HttpClient http, CommitAllFixture ai, string? realModel, bool browser, CancellationToken token)
    {
        var endpoint = $"/api/plugins/git-commit/projects/{projectId}";
        var real = realModel is not null;
        var model = realModel ?? "fixture/commit-message";
        await File.WriteAllTextAsync(Path.Combine(directory, "delete.txt"), "delete this\n", token);
        await File.WriteAllTextAsync(Path.Combine(directory, "staged-only.txt"), "baseline\n", token);
        await Git(directory, "add", "--all"); await Git(directory, "commit", "-m", "seed tracked deletion");
        await File.WriteAllTextAsync(Path.Combine(root, ".git/info/exclude"), "ignored.txt\n", token);
        await File.WriteAllTextAsync(Path.Combine(directory, "ignored.txt"), "must stay ignored\n", token);
        var initialHead = await Git(directory, "rev-parse", "HEAD");
        await File.WriteAllTextAsync(Path.Combine(directory, "file.txt"), "value = 2\n", token); await Git(directory, "add", "file.txt");
        await File.WriteAllTextAsync(Path.Combine(directory, "staged-only.txt"), "only staged content\n", token); await Git(directory, "add", "staged-only.txt");
        await File.WriteAllTextAsync(Path.Combine(directory, "file.txt"), "value = 3\n", token);
        await File.WriteAllTextAsync(Path.Combine(directory, "новый & файл.txt"), "new content\n", token);
        File.Delete(Path.Combine(directory, "delete.txt"));
        var state = await State();
        Check(state.GetProperty("staged").GetProperty("files").GetArrayLength() == 2 && state.GetProperty("unstaged").GetProperty("files").GetArrayLength() == 3, "All-commit snapshot missed a group");
        var request = Request(state);
        var hook = Path.Combine(root, ".git/hooks/pre-commit"); var marker = Path.Combine(root, ".git/hook-seen.txt");
        await File.WriteAllTextAsync(hook, "#!/bin/sh\ngit show :file.txt > '" + marker.Replace('\\', '/') + "'\n", token);
        JsonElement receipt;
        try { receipt = await Post(request); } finally { File.Delete(hook); }
        var head = await Git(directory, "rev-parse", "HEAD");
        Check(receipt.GetProperty("state").GetString() == "Completed" && head != initialHead && await Git(directory, "show", "HEAD:file.txt") == "value = 3" &&
            await Git(directory, "show", "HEAD:staged-only.txt") == "only staged content" && await Git(directory, "show", "HEAD:новый & файл.txt") == "new content" && await Git(directory, "ls-tree", "--name-only", "HEAD", "delete.txt", "ignored.txt") == "", "All-worktree commit tree is wrong");
        Check((await File.ReadAllTextAsync(marker, token)).Trim() == "value = 3", "Native hook did not see prepared final index");
        Check(await Git(directory, "status", "--porcelain") == "" && await Git(directory, "rev-parse", "HEAD^") == initialHead, "Index not installed/parent changed");
        if (!real) Check(ai.Calls == 1 && ai.Context.Contains("value = 3") && !ai.Context.Contains("value = 2") && ai.Context.Contains("new content") && ai.Context.Contains("only staged content"), "AI got intermediate staged state instead of final tree");
        Check((await Post(request)).GetRawText() == receipt.GetRawText() && await Git(directory, "rev-parse", "HEAD") == head, "Replay created a second commit");
        await Reject(request with { Model = "fixture/different" }, false);
        await Reject(Request(await State()), false); // Clean tree cannot create an empty commit.
        if (!real)
        {
            // Unstaged-only modifications must change allToken even when HEAD and real index do not change.
            await File.WriteAllTextAsync(Path.Combine(directory, "file.txt"), "value = 4\n", token);
            state = await State(); var stale = Request(state); var indexBefore = await IndexBytes(); var calls = ai.Calls;
            await File.WriteAllTextAsync(Path.Combine(directory, "file.txt"), "value = 5\n", token);
            Check((await State()).GetProperty("allToken").GetString() != state.GetProperty("allToken").GetString(), "Unstaged content did not invalidate token");
            await Reject(stale, false); Check(ai.Calls == calls && Enumerable.SequenceEqual(indexBefore, await IndexBytes()), "Stale request touched AI/index");
            // Changes while AI answers invalidate the prepared tree without installing its staged index.
            ai.DuringCompose = () => File.WriteAllTextAsync(Path.Combine(directory, "late.txt"), "arrived during AI\n", token);
            var changed = Request(await State()); await Reject(changed, true); ai.DuringCompose = null;
            Check(await Git(directory, "rev-parse", "HEAD") == head && Enumerable.SequenceEqual(indexBefore, await IndexBytes()), "Mid-AI changes were committed/staged");
            calls = ai.Calls; await Reject(changed, true); Check(ai.Calls == calls, "Unknown request repeated AI");
            // Successful unstaged/new-only scenario, with no manually staged files at all.
            state = await State(); Check(state.GetProperty("staged").GetProperty("files").GetArrayLength() == 0, "Fixture must have no staged changes");
            await Post(Request(state)); head = await Git(directory, "rev-parse", "HEAD"); Check(await Git(directory, "show", "HEAD:file.txt") == "value = 5" && await Git(directory, "status", "--porcelain") == "", "Unstaged-only AI commit failed");
            await File.WriteAllTextAsync(Path.Combine(directory, "file.txt"), "value = 6\n", token); indexBefore = await IndexBytes();
            await File.WriteAllTextAsync(hook, "#!/bin/sh\nexit 1\n", token);
            try { await Reject(Request(await State()), true); } finally { File.Delete(hook); }
            Check(await Git(directory, "rev-parse", "HEAD") == head && Enumerable.SequenceEqual(indexBefore, await IndexBytes()), "Rejecting hook bypassed or index changed");
            // A configured signer failure must not silently fall back to an unsigned commit.
            await Git(root, "config", "commit.gpgsign", "true"); await Git(root, "config", "gpg.program", "todograph-nonexistent-test-signer");
            try
            {
                await Reject(Request(await State()), true);
                Check(await Git(root, "config", "commit.gpgsign") == "true" && await Git(directory, "rev-parse", "HEAD") == head && Enumerable.SequenceEqual(indexBefore, await IndexBytes()), "Signing configuration was bypassed");
            }
            finally { await Git(root, "config", "--unset", "commit.gpgsign"); await Git(root, "config", "--unset", "gpg.program"); }
            // Model failure is terminal for this request; no stage or commit and no automatic retry.
            ai.Fail = true; var failed = Request(await State()); await Reject(failed, true); calls = ai.Calls; await Reject(failed, true); ai.Fail = false;
            Check(ai.Calls == calls && await Git(directory, "rev-parse", "HEAD") == head && Enumerable.SequenceEqual(indexBefore, await IndexBytes()), "Failed AI changed Git or was retried");
        }
        if (browser)
        {
            // Script runs against this HTTP host and mutates only this owned fixture.
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (var arg in new[] { "tests/PluginWorkflowSmoke/commit-all-browser.mjs", http.BaseAddress!.ToString(), projectId.ToString(), directory, output }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!; await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "AI-commit visible Chrome failed");
        }
        await File.WriteAllTextAsync(Path.Combine(output, "commit-all-result.json"), JsonSerializer.Serialize(new { passed = true, real, model, browser, projectId, directory, initialHead, head = await Git(directory, "rev-parse", "HEAD"), receipt, scriptedCalls = ai.Calls }), token);
        Console.WriteLine("PASS all-worktree AI commit: staged + unstaged + new + deletion, ignored preservation, final-diff context, native hook/index/parent, replay; " + (real ? "REAL MODEL" : "stale/mid-AI change guards, unstaged-only, hook/signing/model failure") + "; " + output);

        async Task<JsonElement> State() { using var response = await http.GetAsync(endpoint + "/state?directory=" + Uri.EscapeDataString(directory), token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, text); return JsonDocument.Parse(text).RootElement.Clone(); }
        AllRequest Request(JsonElement observed) => new(Guid.NewGuid(), directory, observed.GetProperty("allToken").GetString()!, model, null);
        async Task<JsonElement> Post(AllRequest body) { using var response = await http.PostAsJsonAsync(endpoint + "/commit-all", body, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, text); return JsonDocument.Parse(text).RootElement.Clone(); }
        async Task Reject(AllRequest body, bool unknown) { using var response = await http.PostAsJsonAsync(endpoint + "/commit-all", body, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.StatusCode == HttpStatusCode.Conflict && (!unknown || JsonDocument.Parse(text).RootElement.GetProperty("state").GetString() == "Unknown"), "Expected rejection: " + response.StatusCode + " " + text); }
        async Task<byte[]> IndexBytes() => await File.ReadAllBytesAsync(Path.Combine(await Git(directory, "rev-parse", "--absolute-git-dir"), "index"), token);
    }
    private sealed record AllRequest(Guid RequestId, string Directory, string ExpectedToken, string Model, string? Variant);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task<string> Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new Exception(string.Join(' ', args) + ": " + await error); return (await output).Trim();
    }
}

public sealed class CommitAllFixture : IPluginCommitMessageAgent
{
    public int Calls; public string Context = ""; public Func<Task>? DuringCompose; public bool Fail;
    public async Task<string> ComposeAsync(Guid requestId, string directory, string model, string? variant, string context, string stateDirectory, CancellationToken token)
    { Calls++; Context = context; if (DuringCompose is not null) await DuringCompose(); if (Fail) throw new PluginTextFailureException("Fixture provider failure"); return "Зафиксировать все изменения рабочей копии"; }
}
