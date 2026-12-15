using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;
using TodoGraph.Api.Workshop;
using TodoGraph.Infrastructure.Persistence;

internal static class WorkshopIntegrationHttpSmoke
{
    private const string Content = """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>IntegrationHttpProof</AssemblyName><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup><ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App"/><ProjectReference Include="../../../Modules/Contracts/ModuleContracts.csproj"/></ItemGroup></Project>""";
    internal static async Task RunAsync(Func<WebApplication> build, IntegrationRequests inbox, string root, Guid projectId, Guid chatId, long assignment,
        string output, bool browser, CancellationToken token)
    {
        var id = Guid.NewGuid(); var path = $"/api/workshop/projects/{projectId}/chats/{chatId}/integrations/{id}";
        string receipts; WorkshopSourcePlugin plugin;
        // The earlier common smoke has already proved this missing-owner error.
        // Make that OWNED fixture repository available for this feature's healthy
        // UI state instead of hiding real source/API errors with browser mocks.
        var recoveredOwner = Path.Combine(output, "missing-repository"); Directory.CreateDirectory(recoveredOwner);
        var init = new ProcessStartInfo("git") { WorkingDirectory = recoveredOwner, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "init", "--initial-branch=main" }) init.ArgumentList.Add(arg);
        using (var git = Process.Start(init)!)
        { var stdout = git.StandardOutput.ReadToEndAsync(token); var stderr = git.StandardError.ReadToEndAsync(token); await git.WaitForExitAsync(token); Check(git.ExitCode == 0, await stdout + await stderr); }
        foreach (var relative in new[] { "src/Modules/modules.json", "BoyScout.sln" })
        { var target = Path.Combine(root, relative); Directory.CreateDirectory(Path.GetDirectoryName(target)!); await File.WriteAllBytesAsync(target, await File.ReadAllBytesAsync(relative, token), token); }
        var directory = Path.Combine(root, "src/Plugins/Optional/integration-http-proof"); Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "plugin.json"), """{"id":"integration-http-proof","name":"Исходный проект для адресной интеграции и безопасного восстановления","version":"1.0.0","apiVersion":1,"runtimeMode":"isolated-v1","assembly":"IntegrationHttpProof.dll","contributions":[]}""", token);
        await using (var app = build())
        {
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var services = scope.ServiceProvider; var db = services.GetRequiredService<TodoGraphDbContext>();
                var row = await db.DevelopmentAssignments.FindAsync([assignment], token) ?? throw new Exception("Missing original assignment");
                plugin = (await services.GetRequiredService<WorkshopPluginCatalog>().PluginsAsync(token)).Single(item => item.Id == "integration-http-proof");
                receipts = WorkshopVerification.Journal(db, chatId, row.RequestId);
                var engine = new WorkshopProjectWrite(root, Path.Combine(WorkshopVerification.DataRoot(db), "workshop-build-fences"), null, "ORIGINAL-HTTP-ATTRIBUTION");
                await engine.WriteAsync(id, plugin, "IntegrationHttpProof.csproj", "absent", Content, receipts, _ => Task.CompletedTask, token);
            }
            var initial = await Get(http); Check(initial.Report.Status == "Blocked" && initial.Actions.Contains("publish"), "Undelivered plan not visible at its original turn");
            var history = await http.GetFromJsonAsync<JsonObject>($"/api/workshop/projects/{projectId}/chats/{chatId}", token);
            Check(history!["turns"]![0]!["integrations"]!.AsArray().Single()!["requestId"]!.GetValue<Guid>() == id && history["turns"]!.AsArray().Count > 1, "Integration attached to latest rather than its original older turn");
            using (var wrong = await http.PostAsJsonAsync(path, new { assignmentId = assignment + 99999, action = "publish" }, token)) Check(wrong.StatusCode == HttpStatusCode.Conflict, "Foreign assignment accepted");
            using (var cross = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(new { assignmentId = assignment, action = "publish" }) })
            { cross.Headers.Add("Origin", "https://foreign.invalid"); using var rejected = await http.SendAsync(cross, token); Check(rejected.StatusCode == HttpStatusCode.Forbidden, "Cross-origin source decision accepted"); }
            await Post(http, "publish");
            Check(inbox.Drafts.Values.Single().SessionId == "ORIGINAL-HTTP-ATTRIBUTION", "Fresh controller changed original publication attribution");
            await Post(http, "agree");
            var approved = await Get(http); Check(approved.Actions.Contains("apply") && inbox.Replies == 1, "Inline reply was not stored at the original AInbox ID");
            var journal = new WorkshopBuildIntegrationJournal(Path.Combine(receipts, "integrations"), index => index == 0 ? throw new IOException("Owned HTTP restart interruption") : Task.CompletedTask);
            var answer = await inbox.GetAsync(approved.Report.InboxRequestId!.Value, token) ?? throw new Exception("No addressed answer");
            using (Lock(root))
            {
                try { await journal.ApplyAsync(id, plugin, answer, _ => Task.CompletedTask, token); throw new Exception("No partial fixture"); }
                catch (IOException) { }
            }
            Check(!File.Exists(Path.Combine(directory, "IntegrationHttpProof.csproj")), "Partial project escaped metadata-first ordering");
            await app.StopAsync(token);
        }
        // Fresh host scopes/DI and exact old turn. No native prompt or new assignment.
        await using (var app = build())
        {
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            using (Lock(root)) await Post(http, "reconcile");
            var partial = await Get(http); Check(partial.Report.Status == "RepairRequired" && !partial.Actions.Contains("repair"), "Restart replayed partial source without new consent");
            Check(!File.Exists(Path.Combine(directory, "IntegrationHttpProof.csproj")), "Read/reconcile wrote the absent project");
            await Post(http, "prepare-repair");
            var repair = await Get(http); Check(repair.Report.RepairRequestId != repair.Report.InboxRequestId && inbox.Drafts.Count == 2, "Repair reused original apply address");
            inbox.FailRead = true;
            using (var unavailable = await http.GetAsync(path, token)) Check(unavailable.StatusCode == HttpStatusCode.ServiceUnavailable, "AInbox outage was treated as pending consent");
            inbox.FailRead = false;
            var browserOutput = Path.Combine(output, "integration-browser"); Directory.CreateDirectory(browserOutput);
            if (browser)
            {
                Console.WriteLine("Integration Chrome evidence: " + browserOutput);
                using (Lock(root))
                {
                    var start = new ProcessStartInfo("node") { UseShellExecute = false };
                    foreach (var arg in new[] { "tests/PluginWorkshopSmoke/integration-browser.mjs", app.Urls.Single(), projectId.ToString(), chatId.ToString(), id.ToString(), browserOutput }) start.ArgumentList.Add(arg);
                    using var child = Process.Start(start)!; await child.WaitForExitAsync(token); Check(child.ExitCode == 0, "Visible Chrome integration scenario failed");
                }
            }
            else
            {
                await Post(http, "agree");
                using (Lock(root)) await Post(http, "repair");
            }
            var completed = await Get(http);
            Check(completed.Report.Status == "Completed" && await File.ReadAllTextAsync(Path.Combine(directory, "IntegrationHttpProof.csproj"), token) == Content, "Host HTTP maintenance did not complete the exact original source plan");
            Check(inbox.Replies == 2 && inbox.Drafts.Count == 2, "GET/reload/lost reply created additional answers or requests");
            var flow = Path.Combine(receipts, "integrations", id.ToString("N") + "-flow.json"); var savedFlow = await File.ReadAllBytesAsync(flow, token);
            await File.WriteAllTextAsync(flow, "{broken-json", token);
            var retained = await http.GetFromJsonAsync<JsonObject>($"/api/workshop/projects/{projectId}/chats/{chatId}", token);
            Check(retained!["turns"]!.AsArray().Count > 1 && retained["turns"]![0]!["integrations"]![0]!["status"]!.GetValue<string>() == "Unknown", "Broken integration projection hid the otherwise readable history");
            await File.WriteAllBytesAsync(flow, savedFlow, token);
            var attention = await http.GetFromJsonAsync<JsonObject>("/api/workshop/attention", token);
            Check(!attention!["items"]!.AsArray().Any(item => item!["chatId"]!.GetValue<Guid>() == chatId && item["reason"]!.GetValue<string>().Contains("Source-")), "Completed source integration remains as an unresolved navigation request");
            await app.StopAsync(token);
        }
        await File.WriteAllTextAsync(Path.Combine(output, "integration-http-result.json"), JsonSerializer.Serialize(new
        {
            passed = true, actualHostHttpSqlite = true, oldTurnAddressing = true, crossOriginAndAssignmentGuard = true,
            actualHostRestart = true, separateRepairAInboxAddress = true, actualTrustedChild = true, browser,
            id, projectId, chatId, assignment, limits = new[] { "Owned HTTP host/source/database and typed AInbox fixture", "Constructor-only runner seam uses outer real verify and owned root handle; not production FIFO end-to-end", "No live native prompt, Telegram or installed changes" }
        }, new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine("PASS workshop integration HTTP: exact older turn, origin/assignment guards, real host restart, observe-only reconcile, separate inline consent and trusted repair child: " + output);

        async Task<WorkshopIntegrationView> Get(HttpClient http) => await http.GetFromJsonAsync<WorkshopIntegrationView>(path, token) ?? throw new Exception("No integration JSON");
        async Task<WorkshopIntegrationView> Post(HttpClient http, string action)
        {
            using var response = await http.PostAsJsonAsync(path, new { assignmentId = assignment, action }, token);
            var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, action + ": " + response.StatusCode + " " + text);
            return JsonSerializer.Deserialize<WorkshopIntegrationView>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new Exception("No action result");
        }
    }
    private static FileStream Lock(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "artifacts"));
        var stream = new FileStream(Path.Combine(root, "artifacts/build-test.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
        stream.Write(JsonSerializer.SerializeToUtf8Bytes(new { sessionId = Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION") })); stream.Flush(true); return stream;
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}

internal sealed class IntegrationRequests : IInboxTextRequests
{
    private readonly object gate = new(); internal readonly Dictionary<long, PublishTextRequest> Drafts = [];
    private readonly Dictionary<long, InboxTextRequest> requests = []; internal int Replies; internal bool FailRead;
    internal bool Owns(long id) { lock (gate) return requests.ContainsKey(id); }
    public Task<InboxTextRequest> PublishAsync(PublishTextRequest draft, CancellationToken token)
    {
        lock (gate)
        {
            var previous = Drafts.FirstOrDefault(item => item.Value.ExternalId == draft.ExternalId);
            if (previous.Key != 0) { if (previous.Value != draft) throw new InvalidOperationException("Changed source request payload"); return Task.FromResult(requests[previous.Key]); }
            var id = 1_000_000L + Drafts.Count; Drafts[id] = draft; return Task.FromResult(requests[id] = new(id, draft.ExternalId, "pending", null));
        }
    }
    public Task<InboxTextRequest?> GetAsync(long id, CancellationToken token) { lock (gate) { if (FailRead) throw new IOException("Owned AInbox outage"); return Task.FromResult(requests.GetValueOrDefault(id)); } }
    public Task<InboxTextRequest> ReplyAsync(long id, string text, CancellationToken token)
    { lock (gate) { var prior = requests[id]; if (prior.Status != "pending") throw new InvalidOperationException("Already answered"); Replies++; return Task.FromResult(requests[id] = prior with { Status = "answered", Reply = new(text, "consumerApi-fixture") }); } }
    public Task ResolveAsync(long id, string outcome, string? message, CancellationToken token) { lock (gate) requests[id] = requests[id] with { Status = outcome }; return Task.CompletedTask; }
    public Task CancelAsync(long id, CancellationToken token) { lock (gate) requests[id] = requests[id] with { Status = "cancelled" }; return Task.CompletedTask; }
    public Task<IReadOnlyList<InboxTextRequest>> ListAsync(string status, CancellationToken token) { lock (gate) return Task.FromResult<IReadOnlyList<InboxTextRequest>>(requests.Values.Where(item => item.Status == status).ToArray()); }
}
internal sealed class WorkshopRequests(IInboxTextRequests checks, IntegrationRequests integration) : IInboxTextRequests
{
    private IInboxTextRequests For(long id) => integration.Owns(id) ? integration : checks;
    public Task<InboxTextRequest> PublishAsync(PublishTextRequest request, CancellationToken token) => (request.ExternalId.StartsWith("workshop-build-") ? integration : checks).PublishAsync(request, token);
    public Task<InboxTextRequest?> GetAsync(long id, CancellationToken token) => For(id).GetAsync(id, token);
    public Task<InboxTextRequest> ReplyAsync(long id, string text, CancellationToken token) => For(id).ReplyAsync(id, text, token);
    public Task ResolveAsync(long id, string outcome, string? message, CancellationToken token) => For(id).ResolveAsync(id, outcome, message, token);
    public Task CancelAsync(long id, CancellationToken token) => For(id).CancelAsync(id, token);
    public Task<IReadOnlyList<InboxTextRequest>> ListAsync(string status, CancellationToken token) => checks.ListAsync(status, token);
}
