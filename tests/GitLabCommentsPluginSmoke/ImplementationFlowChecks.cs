using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using TodoGraph.Api;
using TodoGraph.Api.Development;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;

internal static class ImplementationFlowChecks
{
    public static async Task RunAsync(string output, string packages, string directory, string server, string mrUrl,
        GitLabFixture gitlab, string[] args, CancellationToken token)
    {
        var database = Path.Combine(output, "implementation.db"); var data = Path.Combine(output, "implementation-data");
        Directory.CreateDirectory(Path.Combine(directory, "fix-targets"));
        foreach (var number in new[] { 1, 5, 6 }) await File.WriteAllTextAsync(Path.Combine(directory, "fix-targets", $"d-{number}.cs"), FixExecutor.Before, token);
        await File.WriteAllTextAsync(Path.Combine(directory, "human-note.txt"), "unrelated human work\n", token);
        var reviewWire = new ReviewWire { AllowExecutors = true }; var executor = new FixExecutor();
        var native = DispatchProxy.Create<IOpenCodeSessionClient, FixNative>();
        using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Warning));
        Guid projectId = Guid.Empty; string api = "", address = ""; JsonObject? accepted = null; long firstAssignment = 0;
        await using (var app = Build())
        {
            await app.Services.InitializeSessionManagementAsync(token); await app.Services.InitializeGitWorkspaceRegistryAsync(token);
            await using (var scope = app.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync(token);
                var project = Project.Create("GitLab accepted fix fixture", directory); projectId = project.Id;
                await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
            }
            api = $"/api/plugins/gitlab-comments/projects/{projectId}";
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var subscribed = await Send(http, HttpMethod.Post, api + "/subscriptions", await WorktreeFixture.SubscribeBody(http, projectId, directory, mrUrl, token));
            address = api + "/subscriptions/" + subscribed["id"]!.GetValue<string>(); await Send(http, HttpMethod.Post, address + "/sync");
            var first = await Review(http, "d-1"); var followed = await Review(http, "d-1", first["id"]!.GetValue<string>(), "Уточнение человека: исправить только проверку null.");
            Check(executor.Sends == 0, "Readonly follow-up never starts an executor");
            var old = await FixRequest(http, first); await Reject(http, address + "/implementations", old, HttpStatusCode.Conflict);
            var request = await FixRequest(http, followed); request["text"] = "Сохранить соседние изменения; только согласованная проверка.";
            var changedToken = request.DeepClone().AsObject(); changedToken["expectedWorktreeToken"] = "obsolete";
            await Reject(http, address + "/implementations", changedToken, HttpStatusCode.Conflict);
            var wrongDirectory = request.DeepClone().AsObject(); wrongDirectory["directory"] = output;
            using (var denied = await http.PostAsJsonAsync(address + "/implementations", wrongDirectory, token)) Check(!denied.IsSuccessStatusCode, "Another directory cannot receive accepted proposal");
            accepted = request; var receipt = await Send(http, HttpMethod.Post, address + "/implementations", request); firstAssignment = receipt["id"]!.GetValue<long>();
            Check(receipt["status"]!.GetValue<string>() == "Queued" && executor.Sends == 0, "Explicit acceptance admits one job without synchronous execution");
            Check((await Send(http, HttpMethod.Post, address + "/implementations", request))["id"]!.GetValue<long>() == firstAssignment, "Lost HTTP response replays the exact acceptance");
            var changed = request.DeepClone().AsObject(); changed["text"] = "Other intent"; await Reject(http, address + "/implementations", changed, HttpStatusCode.Conflict);
            var duplicate = request.DeepClone().AsObject(); duplicate["requestId"] = Guid.NewGuid().ToString(); await Reject(http, address + "/implementations", duplicate, HttpStatusCode.Conflict);
            await Run(app, firstAssignment);
            var state = await Implementations(http); var execution = state["items"]![0]!["execution"]!;
            Check(execution["status"]!.GetValue<string>() == "Completed" && executor.Sends == 1, "Actual assignment driver completes accepted GitLab action");
            Check(await File.ReadAllTextAsync(Path.Combine(directory, "fix-targets", "d-1.cs"), token) == FixExecutor.After &&
                await File.ReadAllTextAsync(Path.Combine(directory, "human-note.txt"), token) == "unrelated human work\n", "Controlled executor changes the accepted fixture code and preserves unrelated work");
            var context = JsonNode.Parse(executor.LastContext)!;
            Check(context["userAction"]!["source"]!.GetValue<string>() == "PluginAction" && context["userAction"]!["text"]!.GetValue<string>() == request["text"]!.GetValue<string>() &&
                context["approvedContext"]!["reply"]!.GetValue<string>() == followed["reply"]!.GetValue<string>() &&
                executor.LastContract.Contains("Do not stage, commit, push, publish, reply/delete/resolve") && executor.LastModel == "fixture/reviewer" && executor.LastVariant == "exact",
                "Actual pre-work input retains exact proposal, human provenance, pinned profile and GitLab/Git write boundaries");
            Check(execution["result"]!["evidence"]!.GetValue<string>().Contains("controlled"), "Result/evidence is linked back to accepted proposal");
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                Check(await db.DevelopmentAssignments.CountAsync(token) == 1 && await db.TaskSupplements.AllAsync(row => row.Source == "PluginAction", token) &&
                    !await db.Projects.SelectMany(project => project.Tasks).AnyAsync(token), "One durable assignment; no synthetic TaskChat or fake project task");
            }
            // Cancel queued work, then re-read/replay through the plugin's addressed control endpoint.
            var next = await Review(http, "d-2"); var concurrentRequest = await FixRequest(http, next);
            var concurrent = await Task.WhenAll(http.PostAsJsonAsync(address + "/implementations", concurrentRequest, token), http.PostAsJsonAsync(address + "/implementations", concurrentRequest, token));
            var receipts = new List<JsonNode>();
            foreach (var response in concurrent)
            {
                using (response) { if (response.IsSuccessStatusCode) receipts.Add(JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!); else Check(response.StatusCode == HttpStatusCode.Conflict, "Concurrent acceptance reports held lease rather than another dispatch"); }
            }
            Check(receipts.Count > 0 && receipts.Select(receipt => receipt["id"]!.GetValue<long>()).Distinct().Count() == 1, "Concurrent identical acceptance yields one assignment identity");
            var nextReceipt = receipts[0];
            var id = nextReceipt["id"]!.GetValue<long>(); var control = new { requestId = Guid.NewGuid(), action = "stop", expectedRevision = nextReceipt["revision"]!.GetValue<int>() };
            var controlPath = address + $"/implementations/{id}/control";
            await WorktreeFixture.Git(directory, token, "switch", "--no-track", "-c", "fixture/other");
            var historical = await Implementations(http);
            Check(!historical["available"]!.GetValue<bool>() && historical["items"]!.AsArray().Any(item => item!["receipt"]?["id"]?.GetValue<long>() == id),
                "Branch switch retains visible execution history/control while refusing new acceptance");
            Check((await Send(http, HttpMethod.Post, controlPath, control))["status"]!.GetValue<string>() == "Cancelled" &&
                (await Send(http, HttpMethod.Post, controlPath, control))["status"]!.GetValue<string>() == "Cancelled", "Stop is addressed and exact replay is safe");
            await WorktreeFixture.Git(directory, token, "switch", "feature/review");
            await Run(app, id); Check(executor.Sends == 1, "Stopped queued action cannot dispatch later");
            // A changed local tracked file after acceptance must fence the next native submission.
            next = await Review(http, "d-3"); nextReceipt = await Send(http, HttpMethod.Post, address + "/implementations", await FixRequest(http, next)); id = nextReceipt["id"]!.GetValue<long>();
            await File.AppendAllTextAsync(Path.Combine(directory, "fixture.txt"), "human changes after acceptance\n", token);
            await Run(app, id); state = await Implementations(http);
            Check(state["items"]!.AsArray().Single(item => item!["receipt"]?["id"]?.GetValue<long>() == id)!["execution"]!["status"]!.GetValue<string>() == "Cancelled" && executor.Sends == 1,
                "Changed working files after acceptance prevent dispatch, preserving human changes");
            next = await Review(http, "d-6"); var uncertainRequest = await FixRequest(http, next);
            using (var a = await http.PostAsJsonAsync(address + "/implementations", uncertainRequest, token))
            {
                Check(a.IsSuccessStatusCode, "Acceptance for uncertainty fixture succeeded");
                id = JsonNode.Parse(await a.Content.ReadAsStringAsync(token))!["id"]!.GetValue<long>();
                executor.FailInterrupt = true; await Run(app, id);
                state = await Implementations(http); var uncertain = state["items"]!.AsArray().Single(item => item!["receipt"]?["id"]?.GetValue<long>() == id)!["execution"]!;
                Check(uncertain["status"]!.GetValue<string>() == "Uncertain", "Unconfirmed native drain retains durable uncertainty fence");
                var sent = executor.Sends; await Run(app, id); Check(executor.Sends == sent, "Uncertain job is not automatically re-sent");
                executor.FailInterrupt = false;
                await Send(http, HttpMethod.Post, address + $"/implementations/{id}/control", new { requestId = Guid.NewGuid(), action = "reconcile", expectedRevision = uncertain["revision"]!.GetValue<int>() });
                await Run(app, id); state = await Implementations(http);
                Check(executor.Sends == sent && state["items"]!.AsArray().Single(item => item!["receipt"]?["id"]?.GetValue<long>() == id)!["execution"]!["status"]!.GetValue<string>() == "Completed",
                    "Addressed reconciliation observes original response without repeat tools/input");
            }
            // MR edition changes invalidate proposal acceptance, rather than silently transferring it.
            next = await Review(http, "d-4"); var stale = await FixRequest(http, next); gitlab.Revision++;
            await Reject(http, address + "/implementations", stale, HttpStatusCode.Conflict);
            // Simulate interruption between host commit and plugin receipt publication in this isolated fixture.
            var actionFile = Directory.GetFiles(Path.Combine(data, "review-actions"), "*.json", SearchOption.AllDirectories).Single();
            var intents = JsonNode.Parse(await File.ReadAllTextAsync(actionFile, token))!.AsArray();
            intents.Single(item => item!["request"]!["requestId"]!.GetValue<string>() == accepted["requestId"]!.GetValue<string>())!["receipt"] = null;
            await File.WriteAllTextAsync(actionFile, intents.ToJsonString(), token);
            await app.StopAsync(token);
        }
        await using (var app = Build())
        {
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var before = executor.Sends;
            Check((await Send(http, HttpMethod.Post, address + "/implementations", accepted!))["id"]!.GetValue<long>() == firstAssignment, "Restart repairs missing plugin receipt from original host admission despite later edits/MR edition");
            await Run(app, firstAssignment); Check(executor.Sends == before, "Restart never resubmits completed executor work");
            var pluginSettings = $"/api/plugins/projects/{projectId}/gitlab-comments/enabled";
            await Send(http, HttpMethod.Post, pluginSettings, new { enabled = false });
            using (var denied = await http.GetAsync(address + "/implementations?directory=" + Uri.EscapeDataString(directory) + "&revision=none", token))
                Check(denied.StatusCode == HttpStatusCode.Forbidden, "Disabled plugin's direct implementation endpoint cannot bypass host policy");
            await Send(http, HttpMethod.Post, pluginSettings, new { enabled = true });
            Check((await Implementations(http))["items"]!.AsArray().Any(item => item!["receipt"]?["id"]?.GetValue<long>() == firstAssignment), "Re-enable retains acceptance history and results");
            if (args.Contains("--browser"))
            {
                // Browser uses the same real endpoints; fixture actions stay isolated from user's GitLab.
                var start = new System.Diagnostics.ProcessStartInfo("node") { UseShellExecute = false };
                foreach (var arg in new[] { "tests/GitLabCommentsPluginSmoke/implementation-browser.mjs", app.Urls.Single(), projectId.ToString(), output }) start.ArgumentList.Add(arg);
                using var browser = System.Diagnostics.Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome dialogue/acceptance scenario");
            }
            await PrivateLifecycleChecks.RunAsync(app, http, packages, projectId, output, token);
            await app.StopAsync(token);
        }
        Check(gitlab.Requests.All(request => request.Method == "GET" && request.Authenticated), "Dialogue and acceptance never write to GitLab");
        await File.WriteAllTextAsync(Path.Combine(output, "implementation-result.json"), JsonSerializer.Serialize(new { passed = true, actualHostSqliteDriver = true, controlledExecutor = true, executor.Sends, firstAssignment }), token);
        Console.WriteLine("PASS GitLab acceptance: actual host/SQLite/assignment driver, controlled executor. " + output);

        WebApplication Build()
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Configuration["GitLabComments:ServerUrl"] = server; builder.Configuration["GitLabComments:Token"] = GitLabFixture.Secret; builder.Configuration["GitLabComments:DataDirectory"] = data;
            builder.Configuration["GitLabComments:AutomaticCodeContexts"] = "false";
            builder.Configuration["WorktreeRemovalQueue:DataDirectory"] = Path.Combine(output, "removal-queue");
            builder.Services.AddSessionManagement(database).AddGitWorkspaces().AddGitWorkspaceRegistry(database).AddInboxModule(database).AddTodoGraphModule(builder.Configuration, database);
            builder.Services.AddSingleton<ISessionBackend>(reviewWire).AddSingleton<ISessionTransport>(new ReviewFixtureTransport(database, reviewWire));
            builder.Services.AddSingleton(native).AddSingleton<IDevelopmentExecutorAgent>(executor);
            builder.Services.RemoveAll<IHostedService>();
            var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
            var host = builder.Build(); catalog.Map(host); host.Lifetime.ApplicationStopped.Register(catalog.Dispose);
            host.MapGet("/api/projects", () => new[] { new { id = projectId, name = "GitLab accepted fix fixture", fullPath = directory } });
            host.MapGet("/api/opencode/models", () => native.ListAvailableModelsAsync(token));
            host.MapGet("/fixture/fix-evidence", async () => new { code = await File.ReadAllTextAsync(Path.Combine(directory, "fix-targets", "d-5.cs"), token), human = await File.ReadAllTextAsync(Path.Combine(directory, "human-note.txt"), token) });
            host.MapGet("/", () => Results.Content(FixturePage.Create(projectId, directory), "text/html"));
            host.MapPost("/fixture/run", async () => { foreach (var id in await host.Services.GetRequiredService<DevelopmentAssignmentDriver>().ListTaskIdsAsync(projectId, token))
                { using var op = host.Services.GetRequiredService<ProcessRunCancellation>().Register(id, token); await host.Services.GetRequiredService<DevelopmentAssignmentDriver>().TryRunAsync(projectId, id, op, op.Token); } return Results.Ok(); });
            return host;
        }
        async Task Run(WebApplication app, long id)
        {
            await using var scope = app.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var row = await db.DevelopmentAssignments.AsNoTracking().SingleAsync(row => row.Id == id, token);
            using var operation = app.Services.GetRequiredService<ProcessRunCancellation>().Register(row.TaskId, token);
            await app.Services.GetRequiredService<DevelopmentAssignmentDriver>().TryRunAsync(projectId, row.TaskId, operation, operation.Token);
        }
        async Task<JsonObject> Review(HttpClient http, string discussion, string? parent = null, string? text = null)
        {
            var view = await Send(http, HttpMethod.Get, api + "/worktree?directory=" + Uri.EscapeDataString(directory)); var sub = view["subscription"]!;
            var note = sub["snapshot"]!["discussions"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == discussion)!; var id = Guid.NewGuid();
            await Send(http, HttpMethod.Post, address + "/reviews", new { requestId = id, discussionId = discussion, expectedVersion = note["version"]!.GetValue<string>(), expectedBinding = sub["reviewBinding"]!.GetValue<string>(),
                model = "fixture/reviewer", variant = "exact", directory, expectedWorktreeRevision = view["revision"]!.GetValue<string>(), parentReviewId = parent, text });
            // Exercise the plugin runner against its normal durable job, not a fabricated analysis result.
            // The endpoint queues a task through the registered runner; wait for its persisted result.
            // Contract 4 confirms the current remote edition after the model reply;
            // the fixture must wait for that bounded real read, not only native input.
            var deadline = System.Diagnostics.Stopwatch.StartNew(); JsonNode? last = null;
            while (deadline.Elapsed < TimeSpan.FromSeconds(45))
            {
                var list = await Send(http, HttpMethod.Get, api + "/subscriptions");
                var job = list.AsArray().SelectMany(item => item!["reviews"]!.AsArray()).Single(item => item!["id"]!.GetValue<string>() == id.ToString())!;
                last = job;
                if (job["status"]!.GetValue<string>() == "Answered") return job.AsObject();
                if (job["status"]!.GetValue<string>() is not ("Queued" or "Running")) break;
                await Task.Delay(100, token);
            }
            throw new Exception("Review did not answer: " + last?.ToJsonString());
        }
        async Task<JsonObject> FixRequest(HttpClient http, JsonObject review)
        {
            var view = await Send(http, HttpMethod.Get, api + "/worktree?directory=" + Uri.EscapeDataString(directory));
            return JsonSerializer.SerializeToNode(new { requestId = Guid.NewGuid(), reviewId = review["id"]!.GetValue<string>(), directory,
                expectedWorktreeRevision = view["revision"]!.GetValue<string>(), expectedWorktreeToken = view["token"]!.GetValue<string>(), expectedRunId = (Guid?)null,
                model = "fixture/reviewer", variant = "exact", text = "" })!.AsObject();
        }
        async Task<JsonNode> Implementations(HttpClient http)
        {
            var view = await Send(http, HttpMethod.Get, api + "/worktree?directory=" + Uri.EscapeDataString(directory));
            return await Send(http, HttpMethod.Get, address + "/implementations?" + "directory=" + Uri.EscapeDataString(directory) + "&revision=" + view["revision"]!.GetValue<string>());
        }
        async Task<JsonNode> Send(HttpClient http, HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path); if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await http.SendAsync(request, token); var text = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode, method + " " + path + " " + response.StatusCode + " " + (response.IsSuccessStatusCode ? "" : text), quiet: true);
            return JsonNode.Parse(text)!;
        }
        async Task Reject(HttpClient http, string path, object body, HttpStatusCode expected)
        { using var response = await http.PostAsJsonAsync(path, body, token); Check(response.StatusCode == expected, "Rejected unsafe action: " + await response.Content.ReadAsStringAsync(token)); }
    }
    private static void Check(bool condition, string message, bool quiet = false) { if (!condition) throw new Exception(message); if (!quiet) Console.WriteLine("PASS " + message); }
}

internal sealed class FixExecutor : IDevelopmentExecutorAgent
{
    public const string Before = "public object Read(object input) => input.ToString();\n";
    public const string After = "public object Read(object input) => input?.ToString();\n";
    public int Sends; public string LastContract = "", LastContext = ""; public string? LastModel, LastVariant;
    public bool FailInterrupt;
    private readonly Dictionary<string, string> answers = [];
    public Task<DevelopmentExecutorObservation> ObserveAsync(Guid chatId, string messageId, string directory, CancellationToken token) => Task.FromResult(new DevelopmentExecutorObservation(answers.GetValueOrDefault(messageId), false));
    public Task InterruptAsync(Guid chatId, CancellationToken token) => FailInterrupt ? Task.FromException(new HttpRequestException("Fixture: native drain unknown")) : Task.CompletedTask;
    public async Task<string> RunAsync(Guid chatId, string messageId, ProcessDto profile, string contract, string context, CancellationToken token)
    {
        Sends++; LastContract = contract; LastContext = context; LastModel = profile.OpenCodeModel; LastVariant = profile.OpenCodeVariant;
        var proposal = JsonNode.Parse(context)!["approvedContext"]!;
        var discussion = proposal["discussionId"]!.GetValue<string>();
        if (discussion is not ("d-1" or "d-5" or "d-6")) throw new InvalidOperationException("Unexpected controlled fix target");
        await File.WriteAllTextAsync(Path.Combine(proposal["directory"]!.GetValue<string>(), "fix-targets", discussion + ".cs"), After, token);
        var answer = "{\"outcome\":\"Completed\",\"summary\":\"Согласованная проверка null исправлена\",\"evidence\":\"controlled fixture; real bounded fixture edit; unrelated human-note.txt preserved; no native provider-generated code\"}";
        answers[messageId] = answer; return answer;
    }
}
public class FixNative : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        nameof(IOpenCodeSessionClient.ListAvailableModelsAsync) => Task.FromResult<IReadOnlyList<OpenCodeModelOption>>([new("fixture/reviewer", "Fixture reviewer/executor", "fixture", ["exact"])]),
        nameof(IOpenCodeSessionClient.ListPendingInboxItemsAsync) => Task.FromResult<IReadOnlyList<OpenCodeInboxItem>>([]),
        nameof(IOpenCodeSessionClient.IsSessionWaitingAsync) => Task.FromResult(false),
        nameof(IOpenCodeSessionClient.GetSessionActivityAsync) => Task.FromResult(new OpenCodeSessionActivity(null, null, null, [])),
        _ => throw new NotSupportedException(method.Name)
    };
}
