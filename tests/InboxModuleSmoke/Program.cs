using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");
var root = Path.GetFullPath(Path.Combine("artifacts", "inbox-module", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
var database = Path.Combine(root, "test.db");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var token = deadline.Token;
var source = new FixtureFeed();
var access = new FixtureAccess();
var responder = new FixtureResponder();
const string endpoint = "/api/inbox/notifications";
WebApplication MakeApp()
{
    var builder = WebApplication.CreateBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Services.AddInboxModule(database);
    builder.Services.AddSingleton<IInboxFeedSource>(source);
    builder.Services.AddSingleton<IInboxAccessRequests>(access);
    builder.Services.AddSingleton<IInboxRequestResponder>(responder);
    var app = builder.Build();
    app.MapInboxModule();
    return app;
}
var app = MakeApp();
async Task Initialize()
{
    await app.Services.InitializeInboxModuleAsync(token);
    await app.StartAsync(token);
}
async Task<HttpResponseMessage> Post(HttpClient http, PublishInboxNotification request) =>
    await http.PostAsJsonAsync(endpoint, request, token);
async Task<InboxNotification> Read(HttpResponseMessage response) =>
    (await response.Content.ReadFromJsonAsync<InboxNotification>(token))!;
async Task<long> Count(string table)
{
    if (table is not ("inbox_notifications" or "inbox_module_migrations" or "sentinel")) throw new Exception("Bad test table.");
    await using var connection = new SqliteConnection("Data Source=" + database);
    await connection.OpenAsync(token);
    using var command = connection.CreateCommand(); command.CommandText = "SELECT COUNT(*) FROM " + table;
    return Convert.ToInt64(await command.ExecuteScalarAsync(token));
}
try
{
    await using (var connection = new SqliteConnection("Data Source=" + database))
    {
        await connection.OpenAsync(token);
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE sentinel (value TEXT NOT NULL); INSERT INTO sentinel VALUES ('unrelated module data');";
        await command.ExecuteNonQueryAsync(token);
    }
    await Initialize();
    using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    Check(await Count("sentinel") == 1 && await Count("inbox_module_migrations") == 1, "own migrations preserve an existing unrelated table");
    var request = new PublishInboxNotification("session-fixture", "event-1", "Уведомление без задачи", "Точный текст\n**Не выдаёт доступ.**", null);
    using var created = await Post(http, request);
    Check(created.StatusCode == HttpStatusCode.Created, "standalone module creates a notification without task/process/OpenCode");
    var original = await Read(created);
    Check(original.Id != Guid.Empty && original.Sequence > 0 && original.Message == request.Message && original.SessionId is null && original.ReadAt is null,
        "server supplies durable identity/time and preserves notification contents");
    Check(created.Headers.Location?.ToString() == endpoint + "/" + original.Id, "created notification has a read URL");
    Check(await http.GetFromJsonAsync<InboxNotification>(created.Headers.Location, token) == original, "GET returns the saved record");
    using var repeated = await Post(http, request);
    Check(repeated.StatusCode == HttpStatusCode.OK && await Read(repeated) == original && await Count("inbox_notifications") == 1,
        "identical POST is idempotent and retains identity/time");
    using var conflicting = await Post(http, request with { Message = "different body" });
    Check(conflicting.StatusCode == HttpStatusCode.Conflict && await http.GetFromJsonAsync<InboxNotification>(created.Headers.Location, token) == original,
        "reused idempotency key with different payload returns 409 without overwrite");
    var parallel = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Post(http, request with { ExternalId = "parallel", SessionId = "ses_any_source" })));
    try
    {
        var entries = await Task.WhenAll(parallel.Select(Read));
        Check(parallel.Count(response => response.StatusCode == HttpStatusCode.Created) == 1 &&
            parallel.All(response => response.IsSuccessStatusCode) && entries.Select(entry => entry.Id).Distinct().Count() == 1 && await Count("inbox_notifications") == 2,
            "concurrent POSTs share one notification; arbitrary session attribution requires no task link");
    }
    finally { foreach (var response in parallel) response.Dispose(); }
    using var otherSource = await Post(http, request with { Source = "another-module" });
    Check(otherSource.StatusCode == HttpStatusCode.Created && (await Read(otherSource)).Id != original.Id, "externalId is namespaced by source");
    var firstPage = (await http.GetFromJsonAsync<InboxNotificationPage>(endpoint + "?limit=2", token))!;
    Check(firstPage.Items.Count == 2 && firstPage.NextBefore is not null, "bounded first page supplies a continuation cursor");
    using var newer = await Post(http, request with { ExternalId = "new-after-first-page" });
    newer.EnsureSuccessStatusCode();
    var secondPage = (await http.GetFromJsonAsync<InboxNotificationPage>(endpoint + "?limit=2&before=" + firstPage.NextBefore, token))!;
    Check(secondPage.Items.Count == 1 && secondPage.Items[0] == original && secondPage.NextBefore is null &&
        !firstPage.Items.Select(item => item.Id).Intersect(secondPage.Items.Select(item => item.Id)).Any(), "new arrivals do not duplicate or shift cursor history");
    using var readResponse = await http.PutAsync(endpoint + "/" + original.Id + "/read", null, token);
    readResponse.EnsureSuccessStatusCode(); var marked = await Read(readResponse);
    Check(marked.ReadAt is not null && marked.Id == original.Id, "mark-read persists a server timestamp");
    using var readAgain = await http.PutAsync(endpoint + "/" + original.Id + "/read", null, token);
    Check(await Read(readAgain) == marked, "mark-read is idempotent");
    using var repeatedAfterRead = await Post(http, request);
    Check(await Read(repeatedAfterRead) == marked, "republication does not resurrect a read notification");
    var unread = (await http.GetFromJsonAsync<InboxNotificationPage>(endpoint + "?unreadOnly=true", token))!;
    Check(unread.Items.Count == 3 && unread.Items.All(item => item.ReadAt is null), "unread filter omits acknowledged notifications");
    foreach (var bad in new[] { request with { Source = " " }, request with { ExternalId = "" }, request with { Title = new string('x', 241) },
                 request with { Message = new string('x', 16001) }, request with { SessionId = " " } })
    {
        using var invalid = await Post(http, bad);
        Check(invalid.StatusCode == HttpStatusCode.BadRequest, "invalid notification field rejected");
    }
    foreach (var query in new[] { "?limit=0", "?limit=101", "?before=0", "?before=-1", "?limit=bad" })
    {
        using var invalid = await http.GetAsync(endpoint + query, token);
        Check(invalid.StatusCode == HttpStatusCode.BadRequest, "invalid pagination rejected: " + query);
    }
    using var missing = await http.GetAsync(endpoint + "/" + Guid.NewGuid(), token);
    using var missingRead = await http.PutAsync(endpoint + "/" + Guid.NewGuid() + "/read", null, token);
    Check(missing.StatusCode == HttpStatusCode.NotFound && missingRead.StatusCode == HttpStatusCode.NotFound, "unknown notification cannot be read or acknowledged");
    using var malformed = await http.PostAsync(endpoint, new StringContent("not JSON", Encoding.UTF8, "application/json"), token);
    Check(malformed.StatusCode == HttpStatusCode.BadRequest, "malformed JSON rejected");
    foreach (var origin in new[] { "https://example.org", "http://127.0.0.1:1", "null" })
    {
        using var foreign = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(request with { ExternalId = "foreign" }) };
        foreign.Headers.Add("Origin", origin);
        using var denied = await http.SendAsync(foreign, token);
        Check(denied.StatusCode == HttpStatusCode.Forbidden, "foreign or opaque browser origin rejected");
    }
    using var local = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(request with { ExternalId = "same-origin" }) };
    local.Headers.Add("Origin", http.BaseAddress!.GetLeftPart(UriPartial.Authority));
    using var allowed = await http.SendAsync(local, token);
    Check(allowed.StatusCode == HttpStatusCode.Created, "same-origin UI may publish notifications");
    using var rebound = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(request with { ExternalId = "rebound" }) };
    rebound.Headers.Host = "attacker.invalid";
    rebound.Headers.Add("Origin", "http://attacker.invalid");
    using var reboundResponse = await http.SendAsync(rebound, token);
    Check(reboundResponse.StatusCode == HttpStatusCode.Forbidden, "matching foreign Host/Origin cannot bypass the loopback-origin boundary");
    Check(await Count("inbox_notifications") == 5, "invalid/conflicting/foreign requests created no extra entries");

    var feed = await http.GetFromJsonAsync<JsonElement>("/api/inbox/entries", token);
    Check(feed.GetProperty("items").GetArrayLength() == 6 && feed.GetProperty("items").EnumerateArray().Any(item => item.GetProperty("id").GetString() == "unlinked-session-request"),
        "module feed combines persistent notifications with a source unrelated to tasks");
    source.Unavailable = true;
    var offlineFeed = await http.GetFromJsonAsync<JsonElement>("/api/inbox/entries", token);
    Check(offlineFeed.GetProperty("items").GetArrayLength() == 5 && offlineFeed.GetProperty("sourceErrors").GetArrayLength() == 1,
        "offline source does not hide notifications and is explicitly reported");
    source.Unavailable = false;
    using var accessResponse = await http.PostAsJsonAsync("/api/inbox/access-requests", new RequestInboxAccess("ses_unlinked", "external_directory", ["C:/fixture-only/*"], "Read fixture instructions"), token);
    var accessResult = await accessResponse.Content.ReadFromJsonAsync<InboxAccessResult>(token);
    Check(accessResponse.StatusCode == HttpStatusCode.Accepted && accessResult?.Effect == "ask" && access.Last?.SessionId == "ses_unlinked",
        "access API passes session/action/resources/reason to a trusted policy adapter without granting");
    using var badAccess = await http.PostAsJsonAsync("/api/inbox/access-requests", new RequestInboxAccess("", "read", [], ""), token);
    Check(badAccess.StatusCode == HttpStatusCode.BadRequest, "invalid access request rejected before reaching adapter");
    foreach (var reply in new[] { "once", "always", "reject" })
    {
        using var answered = await http.PostAsJsonAsync("/api/inbox/entries/fixture/permission", new InboxPermissionDecision(reply), token);
        Check(answered.StatusCode == HttpStatusCode.OK && responder.LastPermission == reply, "permission decision forwarded exactly: " + reply);
    }
    using var invalidReply = await http.PostAsJsonAsync("/api/inbox/entries/fixture/permission", new InboxPermissionDecision("allow"), token);
    using var staleReply = await http.PostAsJsonAsync("/api/inbox/entries/stale/permission", new InboxPermissionDecision("once"), token);
    Check(invalidReply.StatusCode == HttpStatusCode.BadRequest && staleReply.StatusCode == HttpStatusCode.Conflict, "invalid and stale permission replies are distinct");
    using var questionReply = await http.PostAsJsonAsync("/api/inbox/entries/fixture/answer", new InboxQuestionAnswer([["Ответ", "Вариант 2"]]), token);
    using var rejectedQuestion = await http.PostAsJsonAsync("/api/inbox/entries/fixture/reject", new { }, token);
    Check(questionReply.StatusCode == HttpStatusCode.OK && responder.LastAnswers![0].SequenceEqual(["Ответ", "Вариант 2"]) &&
        rejectedQuestion.StatusCode == HttpStatusCode.OK && responder.Rejected, "question answer ordering and rejection pass through module API");

    await app.StopAsync(token); await app.DisposeAsync();
    app = MakeApp(); await Initialize();
    using var restarted = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    Check(await restarted.GetFromJsonAsync<InboxNotification>(endpoint + "/" + marked.Id, token) == marked &&
        await Count("inbox_notifications") == 5 && await Count("inbox_module_migrations") == 1 && await Count("sentinel") == 1,
        "restart/repeated migrations preserve IDs, contents, read state and unrelated data");
    await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { status = "PASS", notifications = 5,
        scope = "Standalone HTTP/SQLite Inbox only; no TodoGraph, OpenCode, model, permission changes or real task mutation" }), token);
    Console.WriteLine("Evidence: " + root);
}
finally { await app.StopAsync(CancellationToken.None); await app.DisposeAsync(); }

static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: " + message); }

sealed class FixtureFeed : IInboxFeedSource
{
    public bool Unavailable;
    public Task<IReadOnlyList<InboxFeedItem>> ListAsync(CancellationToken token) => Unavailable
        ? throw new HttpRequestException("Fixture disconnected")
        : Task.FromResult<IReadOnlyList<InboxFeedItem>>([new("unlinked-session-request", "Question", "ses_unlinked", "Independent session", "", null, null)]);
}
sealed class FixtureAccess : IInboxAccessRequests
{
    public RequestInboxAccess? Last;
    public Task<InboxAccessResult> RequestAsync(RequestInboxAccess request, CancellationToken token)
    { Last = request; return Task.FromResult(new InboxAccessResult(request.SessionId, "per_fixture", "ask")); }
}
sealed class FixtureResponder : IInboxRequestResponder
{
    public string? LastPermission; public string[][]? LastAnswers; public bool Rejected;
    public Task<bool> ReplyToPermissionAsync(string id, string reply, CancellationToken token)
    { if (id != "fixture") return Task.FromResult(false); LastPermission = reply; return Task.FromResult(true); }
    public Task<bool> ReplyToQuestionAsync(string id, string[][] answers, CancellationToken token)
    { if (id != "fixture") return Task.FromResult(false); LastAnswers = answers; return Task.FromResult(true); }
    public Task<bool> RejectQuestionAsync(string id, CancellationToken token)
    { Rejected = id == "fixture"; return Task.FromResult(Rejected); }
}
