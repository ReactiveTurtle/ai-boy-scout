using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal sealed class KnownMrFixture
{
    internal string Server = "", Mode = "Normal";
    internal readonly ConcurrentQueue<(string Method, bool Authenticated, string Resource)> Requests = new();
    internal bool Hold;
    internal readonly SemaphoreSlim Entered = new(0);
    internal TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal int Active, Maximum;
    internal async Task<IResult> Handle(HttpContext context)
    {
        var path = Uri.UnescapeDataString(context.Request.Path.Value!);
        Requests.Enqueue((context.Request.Method, context.Request.Headers["PRIVATE-TOKEN"] == GitLabFixture.Secret, path));
        if (context.Request.Headers["PRIVATE-TOKEN"] != GitLabFixture.Secret) return Results.Unauthorized();
        if (path == "/api/v4/projects/group/subgroup/project")
        {
            if (Hold)
            {
                var active = Interlocked.Increment(ref Active); int before;
                do { before = Volatile.Read(ref Maximum); } while (active > before && Interlocked.CompareExchange(ref Maximum, active, before) != before);
                Entered.Release();
                try { await Release.Task.WaitAsync(context.RequestAborted); }
                finally { Interlocked.Decrement(ref Active); }
            }
            return Results.Json(new { id = 42, path_with_namespace = "group/subgroup/project", web_url = Server + "/group/subgroup/project" });
        }
        if (path == "/api/v4/projects/99")
        {
            if (Mode == "SourceForbidden") return Results.StatusCode(403);
            if (Mode == "SourceMissing") return Results.NotFound();
            return Results.Json(new { id = Mode == "WrongSourceId" ? 100 : 99, path_with_namespace = "fork-owner/project", web_url = Server + "/fork-owner/project" });
        }
        if (path == "/api/v4/projects/group/subgroup/project/merge_requests/7")
        {
            if (Mode == "MrMissing") return Results.NotFound();
            if (Mode == "MrForbidden") return Results.StatusCode(403);
            if (Mode == "Redirect") return Results.Redirect(Server + "/redirect-target");
            if (Mode == "Malformed") return Results.Content("invalid-json", "application/json");
            var value = new JsonObject {
                ["iid"] = Mode == "WrongMr" ? 8 : 7, ["project_id"] = 42, ["target_project_id"] = 42,
                ["source_project_id"] = Mode == "SourceNull" ? null : Mode == "Normal" ? 42 : 99,
                ["web_url"] = (Mode == "ForeignMr" ? "https://foreign.invalid" : Server) + "/group/subgroup/project/-/merge_requests/7",
                ["source_branch"] = "feature/no-issue-key", ["state"] = Mode is "merged" or "closed" or "locked" ? Mode : "opened"
            };
            if (Mode != "NoDraft") value["draft"] = Mode == "Draft";
            return Results.Json(value);
        }
        return Results.NotFound();
    }
}

internal static class KnownMrChecks
{
    internal static async Task Run(string output, string packages, string directory, Guid project, string server, KnownMrFixture upstream, CancellationToken token)
    {
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Configuration["GitLabComments:ServerUrl"] = server; builder.Configuration["GitLabComments:Token"] = GitLabFixture.Secret;
        builder.Configuration["GitLabComments:DataDirectory"] = Path.Combine(output, "lookup-data");
        var settings = new ProjectSettings(project) { DisabledPlugin = "gitlab-mr-search" };
        var summary = new IdentitySearchChecks.ForbiddenSummary();
        builder.Services.AddSingleton<IPluginProjectContext>(new Projects(project, directory));
        builder.Services.AddSingleton<IPluginProjectSettings>(settings); builder.Services.AddSingleton<IGitWorktreeSummaryReader>(summary);
        builder.Services.AddSingleton<IPluginAiProfiles>(new AiProfileFixture());
        using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        using var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
        await using var app = builder.Build(); catalog.Map(app); await app.StartAsync(token);
        using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(40) };
        var url = server + "/group/subgroup/project/-/merge_requests/7";
        string Route(string value) => $"/api/plugins/gitlab-mr-search/projects/{project}/merge-request?url=" + Uri.EscapeDataString(value);
        async Task<JsonElement> Read(string? value = null, HttpStatusCode expected = HttpStatusCode.OK, HttpStatusCode? alternate = null)
        {
            using var response = await http.GetAsync(Route(value ?? url), token);
            var text = await response.Content.ReadAsStringAsync(token);
            Check(response.StatusCode == expected || response.StatusCode == alternate, text);
            Check(!text.Contains(GitLabFixture.Secret), "Lookup leaked credentials");
            return JsonSerializer.Deserialize<JsonElement>(text);
        }
        var api = app.Services.GetRequiredService<IPluginPublicApi>();
        var description = await api.DescribeAsync("gitlab-mr-search", project, token);
        Check(description["api"]!["operations"]!.AsArray().Any(op => op!["id"]!.GetValue<string>() == "lookup"), "Undeclared lookup operation");
        var controlled = await api.ReadAsync("gitlab-mr-search", "lookup", "1.0", project, new() { ["url"] = url }, token);
        Check(controlled["statusCode"]!.GetValue<int>() == 200, controlled.ToJsonString());
        var normal = await Read(url + "#note_1");
        Check(normal.GetProperty("url").GetString() == url && normal.GetProperty("sourceProjectId").GetInt64() == 42 &&
            normal.GetProperty("sourceProject").GetString() == "group/subgroup/project", "Normal MR identity mismatch");
        upstream.Mode = "Fork";
        var fork = await Read();
        Check(fork.GetProperty("targetProjectId").GetInt64() == 42 && fork.GetProperty("sourceProjectId").GetInt64() == 99 &&
            fork.GetProperty("sourceProject").GetString() == "fork-owner/project" && fork.GetProperty("sourceBranch").GetString() == "feature/no-issue-key", "Fork source inferred from target/issue key");
        foreach (var state in new[] { "merged", "closed", "locked" }) { upstream.Mode = state; Check((await Read()).GetProperty("state").GetString() == state, "MR history/state lost"); }
        upstream.Mode = "Draft"; Check((await Read()).GetProperty("draft").GetBoolean(), "Draft lost");
        upstream.Mode = "NoDraft"; Check((await Read()).GetProperty("draft").ValueKind == JsonValueKind.Null, "Missing draft treated as false");
        upstream.Mode = "SourceNull";
        var unknown = await Read();
        Check(unknown.GetProperty("sourceStatus").GetString() == "Unknown" && unknown.GetProperty("sourceProjectId").ValueKind == JsonValueKind.Null, "Unknown source invented");
        foreach (var (mode, status) in new[] { ("SourceForbidden", 403), ("SourceMissing", 404) })
        {
            upstream.Mode = mode; var source = await Read();
            Check(source.GetProperty("sourceStatus").GetString() == "Unavailable" && source.GetProperty("sourceHttpStatus").GetInt32() == status &&
                source.GetProperty("sourceProject").ValueKind == JsonValueKind.Null && source.GetProperty("sourceProjectId").GetInt64() == 99, "Source failure lost MR identity");
        }
        foreach (var mode in new[] { "WrongSourceId", "WrongMr", "ForeignMr", "Malformed", "MrMissing", "MrForbidden", "Redirect" })
        {
            upstream.Mode = mode; var failure = await Read(expected: HttpStatusCode.BadGateway);
            Check(failure.TryGetProperty("code", out _), "Unavailable response lacks an explicit code");
            if (mode == "MrMissing") Check(failure.GetProperty("upstreamStatus").GetInt32() == 404, "MR 404 lost ambiguity");
        }
        upstream.Mode = "Normal";
        var before = upstream.Requests.Count;
        await Read("https://foreign.invalid/group/subgroup/project/-/merge_requests/7", HttpStatusCode.BadRequest);
        await Read(url + "?private_token=fixture-do-not-send", HttpStatusCode.BadRequest);
        Check(upstream.Requests.Count == before, "Rejected URL caused an authenticated outbound request");
        using (var denied = await http.GetAsync($"/api/plugins/gitlab-connection/projects/{project}/read?revision=environment&resource=projects%2F99", token))
            Check(denied.StatusCode == HttpStatusCode.Forbidden, "Direct access to numeric project transport");
        settings.Disabled = true; await Read(expected: HttpStatusCode.Forbidden); settings.Disabled = false;
        Check(upstream.Requests.Count == before, "Disabled/direct transport read contacted GitLab");

        upstream.Hold = true;
        var first = Read(expected: HttpStatusCode.Forbidden, alternate: HttpStatusCode.ServiceUnavailable);
        var second = Read(expected: HttpStatusCode.Forbidden, alternate: HttpStatusCode.ServiceUnavailable);
        await upstream.Entered.WaitAsync(token); await upstream.Entered.WaitAsync(token);
        Check(upstream.Maximum == 2, "Lookup concurrency exceeded shared cap");
        await Read(expected: HttpStatusCode.Conflict);
        using (var denied = await http.GetAsync($"/api/plugins/gitlab-mr-search/projects/{project}/merge-requests?directory=" + Uri.EscapeDataString(directory), token))
            Check(denied.StatusCode == HttpStatusCode.Conflict, "find bypassed shared lookup capacity");
        settings.Disabled = true;
        upstream.Release.TrySetResult(true);
        // The two in-flight results must be rejected when the owner is disabled during their read.
        await first; await second;
        settings.Disabled = false; upstream.Hold = false;
        await Read(); // slots released after failed in-flight reads
        Check(summary.Calls == 0, "Known URL lookup read Git/worktree summary");
        Check(upstream.Requests.All(request => request.Method == "GET" && request.Authenticated), "Non-GET or unauthenticated GitLab call");
        Check(!upstream.Requests.Any(request => request.Resource.Contains("redirect-target")), "Redirect followed");
        Console.WriteLine("PASS known MR lookup: controlled API, fork source identity, state/draft/unknown, partial source availability, mismatch/404/403/redirect, disabled recheck, shared cap and no Git/writes.");
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
