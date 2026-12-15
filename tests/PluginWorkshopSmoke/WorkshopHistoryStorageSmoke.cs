using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Workshop;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;

internal static class WorkshopHistoryStorageSmoke
{
    public static async Task RunAsync(WebApplication app, HttpClient http, string output, string repository, Guid project, Guid foreign,
        Func<WebApplication> rebuild, string? playwright, CancellationToken token)
    {
        var api = $"/api/workshop/projects/{project}/chats";
        var chatId = Guid.NewGuid(); var requestId = Guid.NewGuid();
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a0c0AAAAASUVORK5CYII=");
        await Post(http, api, new { requestId = chatId });
        var path = api + "/" + chatId;
        var originalInput = new { requestId, text = "Сохранённая история и картинка — без повторной отправки", model = "fixture/model", variant = (string?)null };
        var before = await Send(http, path, originalInput, png);
        var assignment = before["turns"]![0]!["execution"]!["id"]!.GetValue<long>();
        var canonical = Path.Combine(output, "workshop-chats", project.ToString("N"));
        var legacy = Path.Combine(repository, ".git/todograph-plugin-receipts/plugin-workshop", project.ToString("N"));
        var originalJson = await File.ReadAllBytesAsync(Path.Combine(canonical, chatId.ToString("N") + ".json"), token);
        await app.StopAsync(token);
        // Simulate the old host's exact layout using only the fixture's own files/DB.
        Directory.CreateDirectory(Path.GetDirectoryName(legacy)!); Directory.Move(canonical, legacy);
        File.Delete(Path.Combine(legacy, "history-import.receipt"));
        var orphaned = canonical + ".import-owned-crash"; Directory.CreateDirectory(orphaned);
        await File.WriteAllTextAsync(Path.Combine(orphaned, "preserved.txt"), "Incomplete old staging, not authoritative", token);

        await using var restarted = rebuild(); await restarted.StartAsync(token);
        using var fresh = new HttpClient { BaseAddress = new(restarted.Urls.Single()) };
        var firstReads = await Task.WhenAll(Get(fresh, path), Get(fresh, path)); // Two bounded cold callers compete for the same first import.
        var imported = firstReads[0];
        Check(JsonNode.DeepEquals(before, imported), "Migration preserves actual HTTP history, pinned original IDs/assignment receipt and state");
        Check(JsonNode.DeepEquals(imported, firstReads[1]), "Cold concurrent import publishes one complete authoritative history, not partial copies");
        Check((await File.ReadAllBytesAsync(Path.Combine(canonical, chatId.ToString("N") + ".json"), token)).SequenceEqual(originalJson), "Legacy conversation JSON is copied byte-for-byte, never remapped");
        Check((await File.ReadAllBytesAsync(Path.Combine(legacy, chatId.ToString("N") + ".json"), token)).SequenceEqual(originalJson), "Original source is retained");
        Check((await fresh.GetByteArrayAsync(path + $"/messages/{requestId}/images/0", token)).SequenceEqual(png), "Copied image has exact original bytes");
        var replay = await Send(fresh, path, originalInput, png);
        Check(replay["turns"]![0]!["execution"]!["id"]!.GetValue<long>() == assignment, "Exact pending replay retains the same real host assignment");
        Check(File.Exists(Path.Combine(orphaned, "preserved.txt")), "Uncommitted prior staging is neither published nor deleted");
        // Explicit finite concurrent callers exercise the one shared import owner, not unbounded fan-out.
        var catalogs = await Task.WhenAll(Get(fresh, "/api/workshop/chats"), Get(fresh, "/api/workshop/chats"));
        Check(catalogs.All(catalog => catalog["items"]!.AsArray().Any(item => item!["id"]!.GetValue<Guid>() == chatId)), "Concurrent catalog reads retain imported chat");

        // A corrupt referenced image must not publish even a partial/empty canonical store.
        var corruptChat = Guid.NewGuid(); var foreignLegacy = Path.Combine(repository, ".git/todograph-plugin-receipts/plugin-workshop", foreign.ToString("N"));
        var record = JsonSerializer.Deserialize<WorkshopRecord>(originalJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var foreignRecord = record with { Workshop = record.Workshop with { Id = corruptChat, ProjectId = foreign },
            Turns = record.Turns.Select(turn => turn with { AssignmentId = null, Rejection = "Owned rejected fixture" }).ToArray() };
        Directory.CreateDirectory(foreignLegacy);
        await File.WriteAllTextAsync(Path.Combine(foreignLegacy, corruptChat.ToString("N") + ".json"), JsonSerializer.Serialize(foreignRecord, new JsonSerializerOptions(JsonSerializerDefaults.Web)), token);
        var foreignImage = Path.Combine(foreignLegacy, "images", corruptChat.ToString("N"), requestId.ToString("N"), "0.image");
        Directory.CreateDirectory(Path.GetDirectoryName(foreignImage)!);
        var altered = png.ToArray(); altered[^1] ^= 1; await File.WriteAllBytesAsync(foreignImage, altered, token);
        // The empty project was already initialized by catalog above. Only this fixture's empty target is removed to reproduce legacy-first import.
        var foreignTarget = Path.Combine(output, "workshop-chats", foreign.ToString("N"));
        Check(Directory.GetFiles(foreignTarget, "*.json").Length == 0, "Only an empty owned fixture target may be reset");
        File.Delete(Path.Combine(foreignTarget, "history-import.receipt")); Directory.Delete(foreignTarget);
        var failed = await Get(fresh, "/api/workshop/chats");
        Check(failed["owners"]!.AsArray().Single(owner => owner!["projectId"]?.GetValue<Guid>() == foreign)!["error"] is not null && !Directory.Exists(foreignTarget), "Corrupt source remains an explicit error, never a partial/empty success");
        Check((await File.ReadAllBytesAsync(foreignImage, token)).SequenceEqual(altered), "Failed import never overwrites the original bad bytes");
        await File.WriteAllBytesAsync(foreignImage, png, token);
        var retried = await Get(fresh, "/api/workshop/chats");
        Check(retried["items"]!.AsArray().Any(item => item!["id"]!.GetValue<Guid>() == corruptChat), "Retry after restoring source imports complete original history");

        await restarted.StopAsync(token);
        var moved = repository + "-offline"; Directory.Move(repository, moved);
        try
        {
            await using var offline = rebuild(); await offline.StartAsync(token);
            using var offlineHttp = new HttpClient { BaseAddress = new(offline.Urls.Single()) };
            var withoutRepo = await Get(offlineHttp, path);
            Check(JsonNode.DeepEquals(before, withoutRepo), "After restart, missing repository/Git does not prevent canonical history reads");
            Check((await offlineHttp.GetByteArrayAsync(path + $"/messages/{requestId}/images/0", token)).SequenceEqual(png), "Images remain readable without source or Git");
            var offlineCatalog = await Get(offlineHttp, "/api/workshop/chats");
            Check(offlineCatalog["owners"]!.AsArray().Single(owner => owner!["projectId"]?.GetValue<Guid>() == project)!["error"] is null, "Migrated source has no legacy error when its repository is missing");
            Check(offlineCatalog["owners"]!.AsArray().Any(owner => owner!["error"] is not null), "An unimported unavailable legacy source is still explicit, not false empty");
            using (var send = await offlineHttp.PostAsJsonAsync(path + "/messages", originalInput with { requestId = Guid.NewGuid() }, token))
                Check(!send.IsSuccessStatusCode, "Missing source still refuses new execution; migration is not authority");
            using (var cross = await offlineHttp.GetAsync($"/api/workshop/projects/{foreign}/chats/{chatId}", token))
                Check(cross.StatusCode == HttpStatusCode.NotFound, "Canonical history retains project/chat isolation");
            await using (var scope = offline.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                Check(await db.DevelopmentAssignments.CountAsync(item => item.RequestId == requestId, token) == 1, "No duplicate assignment on migration/restart/read/replay");
                Check(await db.AgentContextImages.CountAsync(token) == 1, "Host accepted image storage is unchanged");
            }
            await File.WriteAllTextAsync(Path.Combine(output, "history-storage-backend-result.json"), JsonSerializer.Serialize(new {
                passed = true, exactJsonAndImage = true, originalReceipt = assignment, restartWithoutSource = true,
                corruptImageNotPublished = true, retry = true, executionStillDenied = true, browserPassed = false }), token);
            if (playwright is not null)
            {
                var start = new ProcessStartInfo("node") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var arg in new[] { "tests/PluginWorkshopSmoke/history-storage-browser.mjs", playwright, offlineHttp.BaseAddress!.GetLeftPart(UriPartial.Authority), project.ToString(), chatId.ToString(), output }) start.ArgumentList.Add(arg);
                using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
                using var browserDeadline = CancellationTokenSource.CreateLinkedTokenSource(token); browserDeadline.CancelAfter(TimeSpan.FromSeconds(150));
                try { await process.WaitForExitAsync(browserDeadline.Token); Check(process.ExitCode == 0, await stdout + await stderr); }
                finally {
                    if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(CancellationToken.None); }
                    await File.WriteAllTextAsync(Path.Combine(output, "history-storage-browser.log"), await stdout + await stderr, CancellationToken.None);
                }
            }
            await offline.StopAsync(token);
        }
        finally { Directory.Move(moved, repository); }
        await File.WriteAllTextAsync(Path.Combine(output, "history-storage-result.json"), JsonSerializer.Serialize(new {
            passed = true, legacyJsonSha256 = Convert.ToHexString(SHA256.HashData(originalJson)), project, chatId, requestId, assignment,
            exactJsonAndImage = true, oldSourceRetained = true, corruptImageNotPublished = true, retry = true, restartWithoutSource = true,
            executionStillDenied = true, noDuplicateReceipt = true, browser = playwright is not null, installed = false }), token);
        Console.WriteLine("PASS independent workshop history: actual HTTP/SQLite receipts, exact legacy JSON/images, corrupt source/retry, restart without repository, admission/ownership retained. " + output);

        async Task<JsonObject> Send(HttpClient client, string address, object input, byte[] image)
        {
            using var form = new MultipartFormDataContent(); form.Add(new StringContent(JsonSerializer.Serialize(input)), "payload");
            form.Add(new ByteArrayContent(image), "images", "исходное-изображение.png");
            using var response = await client.PostAsync(address + "/messages", form, token); var text = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode, text); return JsonNode.Parse(text)!.AsObject();
        }
        async Task<JsonObject> Get(HttpClient client, string address)
        { using var response = await client.GetAsync(address, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, text); return JsonNode.Parse(text)!.AsObject(); }
        async Task Post(HttpClient client, string address, object input)
        { using var response = await client.PostAsJsonAsync(address, input, token); Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token)); }
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
