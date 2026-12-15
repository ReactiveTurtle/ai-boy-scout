using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "rule-collection", Guid.NewGuid().ToString("N"))).FullName;
var repo = Directory.CreateDirectory(Path.Combine(root, "repo")).FullName; Directory.CreateDirectory(Path.Combine(repo, "src"));
const string original = "Never publish without a separate human approval. <script>window.__collectorInjected=1</script>";
await File.WriteAllTextAsync(Path.Combine(repo, "AGENTS.md"), original);
await File.WriteAllTextAsync(Path.Combine(repo, "src", "AGENTS.md"), "Keep UI text readable and verify long Russian labels without clipping.");
var chats = new Chats(); var agent = new Collector();
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
builder.Services.AddScoped<RuleCollectionService>().AddScoped<RuleReviewService>().AddSingleton<IChatSessions>(chats)
    .AddSingleton<IRuleCollectionAgent>(agent).AddSingleton<RuleCollectionRunner>().AddSingleton<RuleCollectionWorker>();
await using var app = builder.Build(); app.UseDefaultFiles(); app.UseStaticFiles(); app.MapRuleCollectionEndpoints(); app.MapRuleReviewEndpoints(); app.MapProcessEndpoints();
app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (int?)null });
app.MapFallbackToFile("index.html");
Guid projectId, processId;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(); Check(!db.Database.HasPendingModelChanges(), "Model/migration drift.");
    var project = Project.Create("Проект сбора правил с длинным русским названием", repo); projectId = project.Id;
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    var process = TodoGraph.Domain.Processes.Process.Create("Разработка с отдельными правилами и проверкой результата", "Implement");
    process.SetOpenCodeProfile("fixture/collector", "Fixture prompt", "high");
    process.Blocks[0].UpdateStageTitle(process.Blocks[0].Stages[0].Id, "Реализация согласованного изменения");
    process.Blocks[0].SetStageRules(process.Blocks[0].Stages[0].Id, [new("OWN", "Preserve this existing stage obligation.")]);
    process.Blocks[0].AddStage("Проверка результата с длинной русской подписью", "Verify the supplied evidence"); processId = process.Id;
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
}
await app.StartAsync(); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(20) }; var json = RuleReviewJson.Options;
var prefix = $"/api/projects/{projectId}/rule-collections";
async Task<RequestRuleCollection> Request()
{
    var p = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{processId}", json))!;
    var response = await http.PostAsJsonAsync($"/api/projects/{projectId}/rule-review/sources", new PreviewRuleSources(["AGENTS.md", "src/AGENTS.md"], null), json); response.EnsureSuccessStatusCode();
    var sources = (await response.Content.ReadFromJsonAsync<RuleSource[]>(json))!;
    return new(Guid.NewGuid(), processId, p.DefinitionRevision, sources.Select(s => new ExpectedRuleSource(s.Path, s.Sha256)).ToArray(), "fixture/collector", "high");
}
async Task<RuleCollectionSummary> Submit(RequestRuleCollection request)
{
    var response = await http.PostAsJsonAsync(prefix, request, json); Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    return (await response.Content.ReadFromJsonAsync<RuleCollectionSummary>(json))!;
}
async Task<RuleCollectionView> View(Guid id) => (await http.GetFromJsonAsync<RuleCollectionView>(prefix + "/" + id, json))!;
var request = await Request(); var before = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{processId}", json))!;
var submitted = await Submit(request); Check((await Submit(request)).Id == submitted.Id, "Idempotent request duplicated work.");
using (var conflict = await http.PostAsJsonAsync(prefix, request with { Model = "fixture/changed" }, json)) Check(conflict.StatusCode == HttpStatusCode.Conflict, "Request identity accepted another payload.");
using (var stale = await http.PostAsJsonAsync(prefix, (await Request()) with { ExpectedRevision = 0 }, json)) Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale process accepted.");
using (var wrongHash = await http.PostAsJsonAsync(prefix, request with { RequestId = Guid.NewGuid(), Sources = [new("AGENTS.md", "wrong")] }, json)) Check(wrongHash.StatusCode == HttpStatusCode.Conflict, "Changed source edition accepted.");
var runner = app.Services.GetRequiredService<RuleCollectionRunner>(); await runner.ProcessAsync(submitted.Id, default);
var view = await View(submitted.Id); Check(view.Collection.Status == "Draft" && view.Freshness == "Current" && view.Draft!.Rules.Count == 3, "No structured draft/currentness.");
Check(view.Sources.Single(s => s.Path == "src/AGENTS.md").ScopePath == "src" && view.Draft!.Rules.Single(r => r.Id == "NESTED").ScopePath == "src", "Nested source scope lost.");
Check(view.Draft!.Rules.Single(r => r.Id == "UNASSIGNED").UnassignedReason is not null && view.Draft.Issues.Count == 1, "Unmapped candidate/issue disappeared.");
Check((await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{processId}", json))!.SourceText == before.SourceText, "Collector modified the process.");
RuleCollectionInput input;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var row = await db.ProjectRuleCollections.AsNoTracking().SingleAsync(); input = ProjectStageRulePublications.ReadInput(row);
    Check(await db.ProjectRuleSets.CountAsync() == 0 && await db.TaskRuleReviews.CountAsync() == 0 && await db.ProcessRuns.CountAsync() == 0, "Draft activated review/task work.");
}
void Reject(RuleCollectionDraft draft)
{
    var rejected = false;
    try { OpenCodeRuleCollectionAgent.Parse(submitted.Id, input, RuleReviewJson.Write(draft)); } catch (Exception e) when (e is ArgumentException or JsonException) { rejected = true; }
    Check(rejected, "Malformed draft accepted.");
}
var draft = view.Draft!; var first = draft.Rules[0]; var nested = draft.Rules.Single(r => r.Id == "NESTED");
Reject(draft with { CollectionId = Guid.NewGuid() });
Reject(draft with { Sources = draft.Sources.Take(1).ToArray() });
Reject(draft with { Rules = [first, first] });
Reject(draft with { Rules = [first with { Citations = [first.Citations[0] with { Quote = "Not in source" }] }, .. draft.Rules.Skip(1)] });
Reject(draft with { Rules = [first with { Stages = [new(Guid.NewGuid(), "Foreign stage")] }, .. draft.Rules.Skip(1)] });
Reject(draft with { Rules = draft.Rules.Select(r => r.Id == nested.Id ? r with { ScopePath = "." } : r).ToArray() });
Reject(draft with { Rules = draft.Rules.Select(r => r.Id == "UNASSIGNED" ? r with { UnassignedReason = null } : r).ToArray() });
Reject(draft with { Sources = draft.Sources.Select(s => s with { Status = "NoRules" }).ToArray() });
foreach (var bad in new[] { "[]", RuleReviewJson.Write(draft).Replace("\"verificationKind\":\"Execution\"", "\"verificationKind\":2"),
    RuleReviewJson.Write(draft).Replace("\"rules\":", "\"unexpected\":true,\"rules\":"),
    RuleReviewJson.Write(draft).Replace("\"collectionId\":", "\"collectionId\":\"00000000-0000-0000-0000-000000000000\",\"collectionId\":") })
{
    var rejected = false; try { OpenCodeRuleCollectionAgent.Parse(submitted.Id, input, bad); } catch (Exception e) when (e is ArgumentException or JsonException) { rejected = true; }
    Check(rejected, "Unknown/duplicate/numeric/nonobject JSON accepted.");
}
using (var foreign = await http.GetAsync($"/api/projects/{Guid.NewGuid()}/rule-collections/{submitted.Id}")) Check(foreign.StatusCode == HttpStatusCode.NotFound, "Foreign project read accepted.");
using (var traversal = await http.GetAsync(prefix + $"/{submitted.Id}/source?path=../outside&offset=0&length=10")) Check(traversal.StatusCode == HttpStatusCode.BadRequest, "Arbitrary material path accepted.");
await File.AppendAllTextAsync(Path.Combine(repo, "AGENTS.md"), "\nchanged live source");
Check((await View(submitted.Id)).Freshness == "Stale", "Changed source remained current.");
var pinned = await http.GetFromJsonAsync<JsonElement>(prefix + $"/{submitted.Id}/source?path=AGENTS.md&offset=0&length=16384");
Check(pinned.GetProperty("text").GetString() == original, "History read changed to live source.");
await File.WriteAllTextAsync(Path.Combine(repo, "AGENTS.md"), original);

// An active model response cannot close a cancelled request; a competing owner does not create another chat.
var held = await Submit(await Request()); agent.Started = new(TaskCreationOptions.RunContinuationsAsynchronously); agent.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
var running = runner.ProcessAsync(held.Id, default); await agent.Started.Task.WaitAsync(TimeSpan.FromSeconds(15)); var calls = agent.Calls; var creations = chats.Created;
await runner.ProcessAsync(held.Id, default); Check(agent.Calls == calls && chats.Created == creations, "Competing runner duplicated work.");
var holding = await View(held.Id); (await http.PostAsJsonAsync(prefix + $"/{held.Id}/cancel", new RuleCollectionRevisionRequest(holding.Collection.Revision), json)).EnsureSuccessStatusCode();
agent.Hold.TrySetResult(); await running; agent.Hold = null;
Check((await View(held.Id)).Collection.Status == "Cancelled" && (await View(held.Id)).Draft is null, "Late response closed cancelled collection.");

var uncertain = await Submit(await Request()); chats.ThrowAfterCreate = true; await runner.ProcessAsync(uncertain.Id, default); chats.ThrowAfterCreate = false;
creations = chats.Created; await runner.ProcessAsync(uncertain.Id, default);
var uncertainView = await View(uncertain.Id); Check(uncertainView.Collection.Status == "NeedsReconciliation" && chats.Created == creations, "Unknown creation was replayed.");
var chat = chats.Items.Values.Single(c => c.Title == RuleCollectionService.ChatTitle(uncertain.Id));
(await http.PostAsJsonAsync(prefix + $"/{uncertain.Id}/reconcile", new ReconcileRuleCollectionRequest(uncertainView.Collection.Revision, chat.ChatId), json)).EnsureSuccessStatusCode();
await runner.ProcessAsync(uncertain.Id, default); Check((await View(uncertain.Id)).Collection.Status == "Draft" && chats.Created == creations, "Reconciliation did not reuse chat.");

var invalidReply = await Submit(await Request()); agent.InvalidStage = true; await runner.ProcessAsync(invalidReply.Id, default); agent.InvalidStage = false;
Check((await View(invalidReply.Id)).Collection.Status == "Failed" && (await View(invalidReply.Id)).Draft is null, "Worker saved invalid stage mapping as a draft.");
var partial = await Submit(await Request()); agent.BlockedSource = true; await runner.ProcessAsync(partial.Id, default); agent.BlockedSource = false;
Check((await View(partial.Id)).Collection.Status == "PartialDraft" && (await View(partial.Id)).Draft!.Sources.Any(s => s.Status == "Blocked"), "Blocked source was presented as a complete draft.");
var empty = await Submit(await Request()); agent.NoRules = true; await runner.ProcessAsync(empty.Id, default); agent.NoRules = false;
Check((await View(empty.Id)).Collection.Status == "Draft" && (await View(empty.Id)).Draft!.Rules.Count == 0, "Explicit no-rule draft was lost or treated as review activation.");

// Resume a persisted Collecting phase after another host exits; no blind session creation.
var resumed = await Submit(await Request());
var resumeChat = await chats.CreateAsync(new(RuleCollectionService.ChatTitle(resumed.Id), repo, null), default); creations = chats.Created;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.ProjectRuleCollections.Where(row => row.Id == resumed.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, "Collecting")
        .SetProperty(row => row.ChatId, resumeChat.ChatId).SetProperty(row => row.LeaseOwner, "expired-fixture-owner").SetProperty(row => row.LeaseUntil, 1L));
}
await app.Services.GetRequiredService<RuleCollectionWorker>().ProcessPendingAsync(default);
Check((await View(resumed.Id)).Collection.Status == "Draft" && chats.Created == creations, "Restart did not reuse stored chat/input.");
await Approvals.RunAsync(app.Services, http, projectId, processId, submitted.Id, partial.Id, empty.Id, repo);
await using (var scope = app.Services.CreateAsyncScope())
{
    var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>(); var process = (await definitions.GetByIdAsync(processId, default))!;
    process.Rename("Изменённый процесс после сбора"); await definitions.SaveChangesAsync(default);
}
Check((await View(submitted.Id)).Freshness == "Stale" && (await View(submitted.Id)).Draft!.Rules.Count == 3, "Process revision drift erased history or remained current.");
var staleBinding = (await http.GetFromJsonAsync<ProjectStageRuleBindingView>($"{prefix}/bindings/{processId}", json))!;
Check(staleBinding.Current!.Freshness == "Stale" && staleBinding.History.Count == 4, "Published binding failed to retain stale history.");
using (var staleApproval = await http.PostAsJsonAsync(prefix + $"/{submitted.Id}/approve", staleBinding.Current.Approval with { RequestId = Guid.NewGuid(), ExpectedBindingRevision = staleBinding.Revision }, json))
    Check(staleApproval.StatusCode == HttpStatusCode.Conflict, "Changed process allowed draft publication.");
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    Check((await db.ProjectRuleCollections.AsNoTracking().SingleAsync(row => row.Id == submitted.Id)).DraftJson is not null, "Restart lost saved draft.");
    Check((await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(processId, default))!.Blocks[0].Stages[0].Rules.Single().Id == "OWN", "Collector replaced existing own rules.");
}
if (args.Contains("--browser")) await Browser.RunAsync(app, projectId, root);
var beforeRestart = (await http.GetFromJsonAsync<ProjectStageRuleBindingView>($"{prefix}/bindings/{processId}", json))!;
await app.StopAsync();
await Restart.VerifyAsync(Path.Combine(root, "test.db"), projectId, processId, beforeRestart, staleBinding.Current!);
Console.WriteLine("PASS: production collection HTTP/SQLite/runner; pinned sources/process; citations/scopes/stage mapping/unassigned/issues; strict parser; idempotency; no process/policy mutation; staleness; cancellation/late result; competing lease; unknown creation/reconciliation; restart. Evidence: " + root);
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

sealed class Chats : IChatSessions
{
    public int Created; public bool ThrowAfterCreate; public readonly Dictionary<Guid, ChatInfo> Items = [];
    public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token)
    {
        var chat = new ChatInfo(Guid.NewGuid(), request.Title, request.Directory); Items.Add(chat.ChatId, chat); Created++;
        if (ThrowAfterCreate) throw new HttpRequestException("Fixture: creation acknowledgement lost"); return Task.FromResult(chat);
    }
    public Task<ChatInfo?> GetAsync(Guid chatId, CancellationToken token) => Task.FromResult(Items.GetValueOrDefault(chatId));
    public Task<ChatMessages?> ReadMessagesAsync(Guid chatId, int limit, string? cursor, CancellationToken token) => Task.FromResult<ChatMessages?>(null);
}
sealed class Collector : IRuleCollectionAgent
{
    public int Calls; public TaskCompletionSource? Hold; public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool InvalidStage, BlockedSource, NoRules;
    public async Task<RuleCollectionDraft> CollectAsync(Guid id, Guid chatId, RuleCollectionInput input, Func<CancellationToken, Task> demand, CancellationToken token)
    {
        Calls++; await demand(token); Started.TrySetResult(); if (Hold is { } hold) await hold.Task.WaitAsync(token); await demand(token);
        var stages = ProcessTextCodec.Read(input.ProcessSourceText).Blocks.SelectMany(block => block.Stages).ToArray();
        var root = input.Sources.Single(s => s.Path == "AGENTS.md"); var nested = input.Sources.SingleOrDefault(s => s.Path == "src/AGENTS.md");
        var rules = new List<CollectedProjectRule> {
            new("ROOT", root.Content, RuleVerificationKind.Execution, ".", [new(root.Path, 0, root.Content.Length, root.Content)], [new(stages[0].Id, "Применимо к публикации результата реализации.")], null),
            new("UNASSIGNED", "Отдельное наблюдение требует уточнения применимости к выбранным этапам.", RuleVerificationKind.Execution, ".", [new(root.Path, 0, root.Content.Length, root.Content)], [], "Нужен отдельный этап публикации или уточнение владельца операции.") };
        if (nested is not null) rules.Add(new("NESTED", nested.Content, RuleVerificationKind.Source, "src", [new(nested.Path, 0, nested.Content.Length, nested.Content)],
            [new(stages[^1].Id, "Проверяет длинные русские подписи в исходниках этой области.")], null));
        var result = new RuleCollectionDraft(id, rules, input.Sources.Select(s => new RuleCollectionSourceReview(s.Path, "RulesExtracted", "Источник рассмотрен в закреплённой редакции; предложены отдельные кандидаты.")).ToArray(),
            [new("DuplicateCandidate", ["ROOT", "UNASSIGNED"], "Формулировки могут описывать пересекающиеся обязанности; они сохранены отдельно до решения человека.")]);
        if (InvalidStage) result = result with { Rules = [rules[0] with { Stages = [new(Guid.NewGuid(), "Invalid fixture stage")] }, .. rules.Skip(1)] };
        if (BlockedSource) result = result with { Sources = result.Sources.Select((s, i) => i == 0 ? s with { Status = "Blocked", Summary = "Fixture: source remains partially interpreted." } : s).ToArray() };
        if (NoRules) result = result with { Rules = [], Issues = [], Sources = result.Sources.Select(s => s with { Status = "NoRules", Summary = "Fixture: no obligation identified." }).ToArray() };
        return result;
    }
}
