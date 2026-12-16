using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;

public sealed class CommandOnlyPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IPluginWorktreeMutationGuard, Guard>();
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        foreach (var verb in new[] { "start", "stop", "action" })
            endpoints.MapPost("/projects/{projectId:guid}/" + verb, async (Guid projectId, HttpContext http, [FromServices] IConfiguration configuration, CancellationToken token) =>
            {
                if (http.RequestServices.GetService<IApplicationLaunchEngine>() is not null ||
                    http.Features.Get<PluginPublicCommandContext>() is not { HostAdmission: "application-command-v1" } caller || caller.ProjectId != projectId)
                    throw new InvalidOperationException("Command-only fixture received an engine/fake admission");
                using var input = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: token);
                var body = input.RootElement; var id = body.GetProperty("requestId").GetGuid();
                var root = configuration["Fixture:Receipts"]!; Directory.CreateDirectory(root);
                var receipt = Path.Combine(root, id.ToString("N") + ".json");
                if (!File.Exists(receipt)) await File.WriteAllTextAsync(receipt, body.GetRawText(), token);
                return Json(new JsonObject { ["controlContract"] = "fixture-control-v1", ["outcome"] = "observed", ["requestId"] = id.ToString(), ["runId"] = id.ToString(),
                    ["worktree"] = body.GetProperty("directory").GetString(), ["component"] = body.GetProperty("component").GetString(), ["state"] = "ready" });
            });
        endpoints.MapGet("/projects/{projectId:guid}/status", (Guid projectId, string directory, string component, string runId) =>
            Json(new JsonObject { ["controlContract"] = "fixture-control-v1", ["outcome"] = "observed", ["worktree"] = directory, ["component"] = component, ["runId"] = runId, ["state"] = "not-found" }));
        endpoints.MapGet("/projects/{projectId:guid}/observations", (Guid projectId, string directory) =>
            Json(new JsonObject { ["contract"] = "application-launch-observation-v1", ["worktree"] = directory, ["complete"] = true, ["state"] = "ready", ["runs"] = new JsonArray() }));
        endpoints.MapGet("/projects/{projectId:guid}/action-status", (Guid projectId, string directory, string component, string operationId) =>
            Json(new JsonObject { ["controlContract"] = "fixture-control-v1", ["outcome"] = "observed", ["worktree"] = directory, ["component"] = component, ["operationId"] = operationId, ["state"] = "not-found" }));
        endpoints.MapGet("/projects/{projectId:guid}/recovery", async (Guid projectId, string directory, string ownerId, string profileVersion, string component,
            [FromServices] IConfiguration configuration, CancellationToken token) =>
        {
            var file = configuration["Fixture:RecoveryEvidence"]!;
            await File.AppendAllTextAsync(file + ".reads", "read-only evidence\n", token);
            if (File.Exists(file + ".hold"))
            {
                await File.WriteAllTextAsync(file + ".entered", "own bounded check", token);
                while (File.Exists(file + ".hold")) await Task.Delay(20, token);
            }
            var value = await File.ReadAllTextAsync(file, token);
            return Json(new JsonObject { ["contract"] = ApplicationLaunchRecoveryCheck.ContractId, ["directory"] = directory, ["ownerId"] = ownerId,
                ["profileVersion"] = profileVersion, ["component"] = component, ["canClose"] = value != "deny", ["fingerprint"] = value,
                ["summary"] = value == "deny" ? "Own original resource still alive or unconfirmed; no Stop." : "Own fixture resource absent; inspect external effects before closing only the original row." });
        });
    }
    private static IResult Json(JsonObject value) => Results.Content(value.ToJsonString(), "application/json");
    public sealed class Guard : IPluginWorktreeMutationGuard
    {
        public string PluginId => "command-only-fixture";
        public string Contract => IPluginWorktreeMutationGuard.ContractId;
        public Task<IAsyncDisposable> EnterAsync(WorktreeMutationContext context, CancellationToken token) => Task.FromResult<IAsyncDisposable>(new Scope());
        private sealed class Scope : IAsyncDisposable { public ValueTask DisposeAsync() => ValueTask.CompletedTask; }
    }
}
