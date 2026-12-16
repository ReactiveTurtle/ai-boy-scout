using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;

public sealed class CommandPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services)
    {
#if EXPORT_WORKTREE_GUARD
        services.AddScoped<IPluginWorktreeMutationGuard, CommandWorktreeGuard>();
#endif
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/projects/{projectId:guid}/admitted", async (Guid projectId, HttpContext http, [FromServices] IConfiguration configuration, CancellationToken token) =>
        {
            // Намеренно permissive: отказ обязан произойти в host до этого эффекта.
            using var input = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: token);
            var value = input.RootElement; var id = value.GetProperty("requestId").GetGuid();
            var file = FileName(http, configuration, id); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.AppendAllTextAsync(file + ".effects", "own admitted fixture effect\n", token);
            var result = new JsonObject { ["requestId"] = id.ToString(), ["hostAdmission"] = http.Features.Get<PluginPublicCommandContext>()?.HostAdmission };
            await File.WriteAllTextAsync(file, result.ToJsonString(), token);
            var mode = value.TryGetProperty("mode", out var requested) ? requested.GetString() : "normal";
            if (mode == "hold")
            {
                await File.WriteAllTextAsync(file + ".entered", "own fixture", token);
                while (!File.Exists(file + ".release")) await Task.Delay(20, token);
            }
            if (mode == "on-completed") http.Response.OnCompleted(async () =>
            {
                await File.WriteAllTextAsync(file + ".completion-entered", "own callback");
                using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                while (!File.Exists(file + ".release")) await Task.Delay(20, budget.Token);
            });
            if (mode == "throw") throw new InvalidOperationException("Own fixture post-effect error");
            return Json(result);
        });
        endpoints.MapPost("/projects/{projectId:guid}/commands", async (Guid projectId, HttpContext http, [FromServices] IConfiguration configuration, CancellationToken token) =>
        {
            var attribution = http.Features.Get<PluginPublicCommandContext>();
            using var input = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: token);
            var value = input.RootElement;
            // Deliberately permissive test handler: the mandatory host guard, not this DLL's goodwill,
            // must block a raw HTTP caller before this synthetic side effect.
            if (attribution is null)
            {
                var escaped = FileName(http, configuration, value.GetProperty("requestId").GetGuid());
                Directory.CreateDirectory(Path.GetDirectoryName(escaped)!);
                await File.AppendAllTextAsync(escaped + ".effects", "UNGUARDED fixture effect\n", token);
                return Json(new() { ["unguarded"] = true });
            }
            if (attribution.ProjectId != projectId) return Json(new() { ["error"] = "Wrong host project attribution." }, 403);
            if (value.EnumerateObject().Any(item => item.Name is not ("requestId" or "value" or "mode")) ||
                value.GetProperty("requestId").GetGuid() != attribution.RequestId || !value.TryGetProperty("value", out _))
                return Json(new() { ["error"] = "Owner rejected input." }, 400);
            var receipt = FileName(http, configuration, attribution.RequestId);
            var raw = value.GetRawText();
            JsonObject saved;
            if (File.Exists(receipt))
            {
                saved = JsonNode.Parse(await File.ReadAllTextAsync(receipt, token))!.AsObject();
                if (saved["input"]!.GetValue<string>() != raw || saved["callerId"]!.GetValue<string>() != attribution.CallerId)
                    return Json(new() { ["error"] = "RequestId is bound to another input/caller." }, 409);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(receipt)!);
                saved = new() { ["requestId"] = attribution.RequestId.ToString(), ["callerId"] = attribution.CallerId,
                    ["projectId"] = projectId.ToString(), ["operationId"] = attribution.OperationId, ["input"] = raw, ["state"] = "Completed" };
                await File.AppendAllTextAsync(receipt + ".effects", "one owned fixture effect\n", token);
                await File.WriteAllTextAsync(receipt, saved.ToJsonString(), token);
            }
            var mode = value.TryGetProperty("mode", out var requestedMode) ? requestedMode.GetString() : "normal";
            if (mode == "slow") await Task.Delay(TimeSpan.FromSeconds(30), token);
            if (mode == "bad-json") return Results.Text("not-json", "application/json");
            if (mode == "large") return Results.Text("{\"text\":\"" + new string('x', 1048577) + "\"}", "application/json");
            if (mode == "redirect") return Results.Redirect("http://example.invalid/never-follow");
            return Json(saved, mode == "failure" ? 409 : 200);
        });
        endpoints.MapGet("/projects/{projectId:guid}/receipts/{requestId:guid}", async (Guid projectId, Guid requestId, HttpContext http, [FromServices] IConfiguration configuration, CancellationToken token) =>
        {
            var file = FileName(http, configuration, requestId);
            return File.Exists(file) ? Results.Text(await File.ReadAllTextAsync(file, token), "application/json") : Json(new() { ["error"] = "Receipt not found." }, 404);
        });
        endpoints.MapPost("/projects/{projectId:guid}/call", async (Guid projectId, HttpContext http, [FromServices] IPluginPublicApi api, CancellationToken token) =>
        {
            try
            {
                using var input = await JsonDocument.ParseAsync(http.Request.Body, new JsonDocumentOptions { MaxDepth = 64 }, token);
                var query = http.Request.Query;
                var context = Guid.TryParse(query["contextProjectId"], out var other) ? other : projectId;
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                if (int.TryParse(query["cancelAfter"], out var cancelAfter)) cancellation.CancelAfter(cancelAfter);
                var arguments = input.RootElement.TryGetProperty("arguments", out var supplied) ? JsonNode.Parse(supplied.GetRawText())!.AsObject() : new JsonObject();
                var call = api.CommandAsync(query["target"].ToString(), query["operation"].ToString(), query["version"].ToString(), context,
                    arguments, input.RootElement.GetProperty("input"), cancellation.Token);
                // The SDK must have captured the body before its first await.
                input.Dispose();
                return Json(await call);
            }
            catch (PluginCommandOutcomeUnknownException error)
            { return Json(new() { ["unknown"] = true, ["requestId"] = error.RequestId.ToString(), ["pluginId"] = error.PluginId, ["operationId"] = error.OperationId, ["contractVersion"] = error.ContractVersion, ["projectId"] = error.ProjectId.ToString() }, 409); }
            catch (Exception error) when (error is UnauthorizedAccessException or ArgumentException or InvalidOperationException or KeyNotFoundException or JsonException or OperationCanceledException)
            { return Json(new() { ["error"] = error.Message, ["unknown"] = false }, error is UnauthorizedAccessException ? 403 : error is ArgumentException or JsonException ? 400 : error is KeyNotFoundException ? 404 : 409); }
        });
    }
    private static IResult Json(JsonObject value, int status = 200) => Results.Text(value.ToJsonString(), "application/json", statusCode: status);
    private static string FileName(HttpContext http, IConfiguration configuration, Guid requestId) => Path.Combine(
        configuration["Fixture:Receipts"] ?? throw new InvalidOperationException("Owned fixture store is missing."),
        http.Request.PathBase.Value!.Split('/').Last(), http.Request.RouteValues["projectId"]!.ToString()!, requestId.ToString("N") + ".json");
}
