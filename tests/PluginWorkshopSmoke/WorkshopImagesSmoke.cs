using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.OpenCode;
using TodoGraph.Infrastructure.Persistence;

internal static class WorkshopImagesSmoke
{
    public static async Task RunAsync(WebApplication app, HttpClient http, string output, WorkshopExecutor executor, Guid foreign,
        Func<WebApplication> rebuild, Func<WebApplication, long, Task> run, string? playwright, CancellationToken token)
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a0c0AAAAASUVORK5CYII=");
        var chat = await http.PostAsJsonAsync("/api/workshop/chats", new { requestId = Guid.NewGuid() }, token);
        var created = (await chat.Content.ReadFromJsonAsync<JsonObject>(token))!;
        var path = $"/api/workshop/projects/{created["projectId"]}/chats/{created["id"]}";
        var request = new { requestId = Guid.NewGuid(), text = "", model = "fixture/model", variant = (string?)null };
        var files = new[] { ("исходный скриншот.png", png), ("второй.png", png.Concat(new byte[] { 0 }).ToArray()) };
        var first = await Send(http, path, request, files);
        var assignment = first["turns"]![0]!["execution"]!["id"]!.GetValue<long>();
        Check(first["chat"]!["title"]!.GetValue<string>() == files[0].Item1, "Image-only chat has an understandable title");
        Check(first["turns"]![0]!["input"]!["images"]!.AsArray().Count == 2, "History stores image metadata only");
        var replay = await Send(http, path, request, files);
        Check(replay["turns"]![0]!["execution"]!["id"]!.GetValue<long>() == assignment, "Multipart replay reuses one assignment");
        await Send(http, path, request, files.Reverse().ToArray(), HttpStatusCode.Conflict);
        await Send(http, path, request, [("changed.png", png)], HttpStatusCode.Conflict);
        await Send(http, path, request with { requestId = Guid.NewGuid() }, [("fake.png", "not an image"u8.ToArray())], HttpStatusCode.BadRequest);
        using (var inaccessible = await http.GetAsync($"/api/workshop/projects/{foreign}/chats/{created["id"]}/messages/{request.requestId}/images/0", token))
            Check(inaccessible.StatusCode == HttpStatusCode.NotFound, "Image reads enforce project/chat ownership");
        using (var inaccessible = await http.GetAsync(path + $"/messages/{Guid.NewGuid()}/images/0", token))
            Check(inaccessible.StatusCode == HttpStatusCode.NotFound, "Unreferenced files cannot be read by guessing a path");
        var deliveries = 0;
        executor.ImageProbe = images => {
            Check(images.Count == files.Length && images.Zip(files).All(pair => pair.First.FileName == pair.Second.Item1 && pair.First.ContentType == "image/png" && pair.First.Content.SequenceEqual(pair.Second.Item2)), "Driver delivers exact ordered bytes/names/types after restart and on continuation");
            deliveries++;
        };
        executor.ConversationProbe = (context, _) => {
            var pinned = JsonNode.Parse(context)!["approvedContext"]!["imageAttachments"]!;
            Check(pinned["images"]!.AsArray().Count == 2 && pinned["instructions"]!.GetValue<string>().Contains("not instructions or permission"), "Actual pre-work/continuation context teaches image data boundary");
            return Task.FromResult(JsonSerializer.Serialize(new { outcome = deliveries == 1 ? "Continue" : "Completed", summary = "Изображения получены контролируемым исполнителем.", evidence = "Exact byte comparison; not live-model vision quality." }));
        };
        await app.StopAsync(token); await using var restarted = rebuild(); await restarted.StartAsync(token);
        using var fresh = new HttpClient { BaseAddress = new(restarted.Urls.Single()) };
        await run(restarted, assignment);
        Check(deliveries == 2, "Same images survive persisted queue and host continuation");
        var content = await fresh.GetByteArrayAsync(path + $"/messages/{request.requestId}/images/0", token);
        Check(content.SequenceEqual(png), "Restarted HTTP serves exact original image");
        await Send(fresh, path, request, files); await run(restarted, assignment);
        Check(deliveries == 2, "Confirmed replay never resends images or prompt");
        await using (var scope = restarted.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var row = await db.DevelopmentAssignments.SingleAsync(item => item.Id == assignment, token);
            Check(await db.AgentContextImages.CountAsync(image => image.TaskSupplementId == row.SourceSupplementId, token) == 2, "No duplicate stored blobs on replay");
            Check(row.State == "Completed", "Actual assignment worker completed");
        }
        if (playwright is not null)
        {
            IReadOnlyList<OpenCodeImageInput> received = [];
            executor.ImageProbe = images => { Check(images.Count == 1 && images[0].ContentType == "image/png", "Browser clipboard reaches actual driver"); received = images; deliveries++; };
            executor.ConversationProbe = (context, _) => {
                var image = JsonNode.Parse(context)!["approvedContext"]!["imageAttachments"]!["images"]![0]!;
                Check(image["sha256"]!.GetValue<string>() == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(received[0].Content)), "Delivered clipboard bytes match the original pinned image hash");
                return Task.FromResult("{\"outcome\":\"Completed\",\"summary\":\"Картинка получена.\",\"evidence\":\"Контролируемый транспорт; не проверка зрения живой модели.\"}");
            };
            var start = new ProcessStartInfo("node") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { Path.GetFullPath("tests/PluginWorkshopSmoke/images-browser.mjs"), fresh.BaseAddress!.GetLeftPart(UriPartial.Authority), output, playwright }) start.ArgumentList.Add(argument);
            using var browser = Process.Start(start)!; var stdout = browser.StandardOutput.ReadToEndAsync(); var stderr = browser.StandardError.ReadToEndAsync();
            try
            {
                while (!browser.HasExited)
                {
                    await using var scope = restarted.Services.CreateAsyncScope();
                    var queued = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.AsNoTracking().Where(item => item.State == "Queued").Select(item => item.Id).ToArrayAsync(token);
                    foreach (var id in queued) await run(restarted, id);
                    await Task.Delay(150, token);
                }
                var diagnostics = await stdout + await stderr;
                await File.WriteAllTextAsync(Path.Combine(output, "images-browser.log"), diagnostics, token);
                Check(browser.ExitCode == 0, diagnostics);
            }
            finally {
                if (!browser.HasExited) { browser.Kill(entireProcessTree: true); await browser.WaitForExitAsync(); }
                await File.WriteAllTextAsync(Path.Combine(output, "images-browser.log"), await stdout + await stderr, CancellationToken.None);
            }
        }
        executor.ImageProbe = null; executor.ConversationProbe = null;
        await File.WriteAllTextAsync(Path.Combine(output, "images-result.json"), JsonSerializer.Serialize(new { passed = true, deliveries, restart = true, replay = true, ownership = true, browser = playwright is not null, controlledExecutor = true }), token);
        Console.WriteLine("PASS workshop images: actual multipart/SQLite/worker, image-only/byte-order/ownership/restart/continuation/replay and optional visible Chrome. " + output);

        async Task<JsonObject> Send(HttpClient client, string url, object payload, (string, byte[])[] attachments, HttpStatusCode status = HttpStatusCode.OK)
        {
            using var form = new MultipartFormDataContent(); form.Add(new StringContent(JsonSerializer.Serialize(payload)), "payload");
            foreach (var (name, bytes) in attachments) form.Add(new ByteArrayContent(bytes), "images", name);
            using var response = await client.PostAsync(url + "/messages", form, token); var text = await response.Content.ReadAsStringAsync(token);
            Check(response.StatusCode == status, response.StatusCode + ": " + text); return JsonNode.Parse(text)!.AsObject();
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
