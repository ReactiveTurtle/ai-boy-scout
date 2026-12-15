using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModuleContracts.Plugins;

internal static class AiWorktreeChecks
{
    public static async Task RunAsync(string output, string root, Guid projectId, HttpClient http, WorktreePlanFixture ai, string? realModel, bool browser, CancellationToken token)
    {
        var endpoint = $"/api/plugins/git-worktrees/projects/{projectId}";
        if (OperatingSystem.IsWindows())
        {
            // A tiny real checkout exceeding MAX_PATH reproduces the consumer's
            // long descriptive worktree names without cloning a user's project.
            await Git(root, "config", "core.longpaths", "false");
            var relative = Path.Combine("long-path-fixture", new string('a', 65), new string('b', 65), "tracked-file-for-checkout.txt");
            var longFile = Path.Combine(root, relative);
            Check(longFile.Length > 260, "Long-path fixture must actually exceed MAX_PATH");
            Directory.CreateDirectory(Path.GetDirectoryName(longFile)!);
            await File.WriteAllTextAsync(longFile, "preserved long path fixture", token);
            await Git(root, "add", "--", relative); await Git(root, "commit", "-m", "long-path fixture seed");
        }
        await Git(root, "branch", "--no-track", "feature/parent", "main");
        var parentHead = await Git(root, "commit-tree", await Git(root, "rev-parse", "main^{tree}"), "-p", await Git(root, "rev-parse", "main"), "-m", "Parent fixture commit");
        await Git(root, "update-ref", "refs/heads/feature/parent", parentHead);
        await File.WriteAllTextAsync(Path.Combine(root, "AGENTS.md"), "Независимая задача — main. Если пользователь указывает родителя, используй его. Новые ветки начинаются с feature/. Никакого upstream/push.\n", token);
        Directory.CreateDirectory(Path.Combine(root, ".opencode/skills/create-branch"));
        await File.WriteAllTextAsync(Path.Combine(root, ".opencode/skills/create-branch/SKILL.md"), "Fixture naming rule: use short meaningful folder names.\n", token);
        var before = await Git(root, "status", "--porcelain"); var head = await Git(root, "rev-parse", "HEAD");
        var config = await File.ReadAllTextAsync(Path.Combine(root, ".git/config"), token); var index = await File.ReadAllBytesAsync(Path.Combine(root, ".git/index"), token);
        var model = realModel ?? "fixture/commit-message";
        var request = new AiRequest(Guid.NewGuid(), "Новая независимая задача: добавить экспорт отчёта. Назови ветку feature/ai-export, папку ai-export. Создай worktree, код не меняй.", model, null, null);
        var receipt = await Post(request); var result = receipt.GetProperty("result");
        Check(result.GetProperty("kind").GetString() == "Created", receipt.GetRawText());
        var directory = result.GetProperty("directory").GetString()!;
        Check(result.GetProperty("baseRef").GetString() == "refs/heads/main" && result.GetProperty("startCommit").GetString() == head &&
            await Git(directory, "rev-parse", "HEAD") == head && await Git(directory, "symbolic-ref", "--short", "HEAD") == "feature/ai-export" &&
            await Git(root, "for-each-ref", "--format=%(upstream)", "refs/heads/feature/ai-export") == "", "Wrong base/branch/upstream");
        Check((await Post(request)).GetRawText() == receipt.GetRawText(), "Exact creation replay changed result");
        await Reject(request with { Description = "changed payload" });
        var afterIndex = await File.ReadAllBytesAsync(Path.Combine(root, ".git/index"), token);
        Check(await Git(root, "status", "--porcelain") == before && await Git(root, "rev-parse", "HEAD") == head &&
             config == await File.ReadAllTextAsync(Path.Combine(root, ".git/config"), token) && index.SequenceEqual(afterIndex), "AI creation changed canonical worktree/config/index");
        if (realModel is null)
        {
            Check(ai.Calls == 1 && ai.Context.Contains("Fixture naming rule") && ContextText(ai.Context).Contains("Независимая задача") && ai.Context.Contains("refs/heads/feature/parent"), "Missing project rules or inventory in AI context");
            var questionRequest = new AiRequest(Guid.NewGuid(), "Задача зависит от родителя; уточни базу", model, null, null);
            var question = await Post(questionRequest);
            Check(question.GetProperty("result").GetProperty("kind").GetString() == "Question", "Ambiguity did not return question");
            var calls = ai.Calls; Check((await Post(questionRequest)).GetRawText() == question.GetRawText() && ai.Calls == calls, "Question replay repeated input");
            var reply = new AiRequest(Guid.NewGuid(), "Родитель — feature/parent", model, null, questionRequest.RequestId);
            await Reject(reply with { Model = "fixture/other" });
            var child = await Post(reply);
            Check(child.GetProperty("result").GetProperty("baseRef").GetString() == "refs/heads/feature/parent" &&
                child.GetProperty("result").GetProperty("startCommit").GetString() == parentHead &&
                await Git(child.GetProperty("result").GetProperty("directory").GetString()!, "rev-parse", "HEAD") == parentHead &&
                ContextText(ai.Context).Contains("Задача зависит от родителя") && ContextText(ai.Context).Contains("Укажите непосредственную"), "Answer lost original request/question/parent");
            calls = ai.Calls; await Reject(reply with { RequestId = Guid.NewGuid() }); Check(ai.Calls == calls, "One question forked multiple inputs");
            await Reject(new(Guid.NewGuid(), "reply to non-question", model, null, request.RequestId));
            foreach (var mode in new[] { "forged-sha", "unknown-ref", "unsafe-folder", "duplicate-fields", "existing-name", "model-failure" })
            {
                ai.Mode = mode; var failed = await Post(new(Guid.NewGuid(), "Safe failure " + mode, model, null, null));
                Check(failed.GetProperty("result").GetProperty("kind").GetString() == "Failed" && !failed.GetProperty("result").GetProperty("gitStarted").GetBoolean(), "Invalid AI plan not rejected: " + mode);
            }
            ai.Mode = "normal";
            ai.DuringPlan = () => File.AppendAllTextAsync(Path.Combine(root, "AGENTS.md"), "Changed while planning\n", token);
            var stale = await Post(new(Guid.NewGuid(), "Concurrent rules change", model, null, null)); ai.DuringPlan = null;
            Check(stale.GetProperty("result").GetProperty("kind").GetString() == "Failed", "Changed rules were applied");
            ai.DuringPlan = () => Git(root, "branch", "--no-track", "feature/arrived-during-ai", "main");
            stale = await Post(new(Guid.NewGuid(), "Concurrent refs change", model, null, null)); ai.DuringPlan = null;
            Check(stale.GetProperty("result").GetProperty("kind").GetString() == "Failed", "Changed refs were applied");
            ai.Mode = "unknown"; var unknown = new AiRequest(Guid.NewGuid(), "Uncertain AI admission", model, null, null);
            using (var response = await http.PostAsJsonAsync(endpoint + "/create-ai", unknown, token))
                Check(response.StatusCode == HttpStatusCode.Conflict && (await response.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("state").GetString() == "Unknown", "Uncertain admission not preserved");
            calls = ai.Calls; await Reject(unknown); Check(ai.Calls == calls, "Unknown input repeated"); ai.Mode = "normal";
            // Disabled project must not reach planning through its API.
            using (var toggle = await http.PostAsJsonAsync($"/api/plugins/projects/{projectId}/git-worktrees/enabled", new { enabled = false }, token)) Check(toggle.IsSuccessStatusCode, "Cannot disable fixture plugin");
            using (var disabled = await http.PostAsJsonAsync(endpoint + "/create-ai", new AiRequest(Guid.NewGuid(), "disabled", model, null, null), token)) Check(disabled.StatusCode == HttpStatusCode.Forbidden && ai.Calls == calls, "Disabled plugin bypassed");
            using (var toggle = await http.PostAsJsonAsync($"/api/plugins/projects/{projectId}/git-worktrees/enabled", new { enabled = true }, token)) Check(toggle.IsSuccessStatusCode, "Cannot reenable fixture plugin");
        }
        if (realModel is null) await CreationRecoveryChecks.RunAsync(output, root, projectId, http, token);
        if (browser)
        {
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (var value in new[] { "tests/PluginWorkflowSmoke/worktree-ai-browser.mjs", http.BaseAddress!.ToString(), projectId.ToString(), output }) start.ArgumentList.Add(value);
            using var process = Process.Start(start)!; await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "AI worktree visible Chrome failed");
            Check(await Git(root, "for-each-ref", "--format=%(upstream)", "refs/heads/feature/existing-free") == "refs/heads/main" &&
                config == await File.ReadAllTextAsync(Path.Combine(root, ".git/config"), token), "Manual existing mode changed tracking/config");
        }
        await File.WriteAllTextAsync(Path.Combine(output, "worktree-ai-result.json"), JsonSerializer.Serialize(new { passed = true, realModel, model, browser, projectId, directory, receipt, scriptedCalls = ai.Calls }), token);
        Console.WriteLine("PASS AI worktree creation: pinned ref/SHA, project rules, no upstream/config/index/working-file changes, exact replay" +
            (realModel is null ? ", clarification/reply, fork guard, invalid plans, stale refs/rules, model/unknown failures, project disabled" : "; REAL MODEL") + "; " + output);

        async Task<JsonElement> Post(AiRequest body)
        { using var response = await http.PostAsJsonAsync(endpoint + "/create-ai", body, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, text); return JsonDocument.Parse(text).RootElement.Clone(); }
        async Task Reject(AiRequest body)
        { using var response = await http.PostAsJsonAsync(endpoint + "/create-ai", body, token); Check(response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest, "Expected rejection: " + await response.Content.ReadAsStringAsync(token)); }
    }
    private sealed record AiRequest(Guid RequestId, string Description, string Model, string? Variant, Guid? PreviousRequestId);
    private static string ContextText(string context)
    {
        using var parsed = JsonDocument.Parse(context);
        return string.Join("\n", parsed.RootElement.GetProperty("projectRules").EnumerateArray().Select(item => item.GetProperty("text").GetString())
            .Concat(parsed.RootElement.GetProperty("conversation").EnumerateArray().Select(item => item.GetProperty("text").GetString())));
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static async Task<string> Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "--no-optional-locks", "-c", "core.longpaths=true" }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new Exception(await error); return (await output).Trim();
    }
}

public sealed class WorktreePlanFixture : IPluginWorktreePlanningAgent
{
    public int Calls; public string Context = "", Mode = "normal"; public Func<Task>? DuringPlan;
    public async Task<string> PlanAsync(Guid requestId, string directory, string model, string? variant, string context, string stateDirectory, CancellationToken token)
    {
        Calls++; Context = context;
        using var parsed = JsonDocument.Parse(context); var conversation = parsed.RootElement.GetProperty("conversation");
        var text = conversation[conversation.GetArrayLength() - 1].GetProperty("text").GetString()!;
        if (DuringPlan is not null) await DuringPlan();
        if (Mode == "model-failure" || text.Contains("browser-model-failure")) throw new PluginTextFailureException("Fixture model failure");
        if (Mode == "unknown" || text.Contains("browser-unknown")) throw new IOException("Fixture uncertain admission");
        if (text.Contains("уточни") || text.Contains("browser-question")) return JsonSerializer.Serialize(new { kind = "question", question = "Укажите непосредственную родительскую ветку для новой задачи." });
        var parent = text.Contains("feature/parent") ? "refs/heads/feature/parent" : "refs/heads/main";
        var sha = parsed.RootElement.GetProperty("refs").EnumerateArray().Single(item => item.GetProperty("reference").GetString() == parent).GetProperty("commit").GetString();
        var name = text.Contains("ai-export") ? "ai-export" : text.Contains("browser") ? "ai-browser" : "ai-" + requestId.ToString("N")[..10];
        if (Mode == "forged-sha") sha = new string('f', 40);
        if (Mode == "unknown-ref") parent = "refs/heads/not-provided";
        if (Mode == "duplicate-fields") return "{\"kind\":\"question\",\"kind\":\"question\",\"question\":\"not allowed\"}";
        return JsonSerializer.Serialize(new { kind = "create", baseRef = parent, startCommit = sha, branch = Mode == "existing-name" ? "main" : "feature/" + name,
            directoryName = Mode == "unsafe-folder" ? "../outside" : name, reason = "База соответствует указанной зависимости и правилам проекта." });
    }
}
