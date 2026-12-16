using System.Reflection;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModuleContracts.Plugins;
using ModuleContracts.Applications;
using ModuleContracts.Sessions;
using ModuleContracts.GitWorkspaces;
using Microsoft.Extensions.Configuration;

namespace IsolatedRuntimeFixture;

public sealed class FixturePlugin : ITodoGraphPlugin
{
    public FixturePlugin()
    {
        // Owned fault-test hooks only: they are NOT part of a production package or host configuration.
        if (Environment.GetEnvironmentVariable("TODOGRAPH_FIXTURE_CONSTRUCTOR_LOG") is { Length: > 0 } log)
            File.AppendAllText(log, LocalState.PluginId + "|" + LocalState.Version + "\n");
        if (LocalState.PluginId == "isolated-proof" && LocalState.Version == "1.1.0.0" &&
            Environment.GetEnvironmentVariable("TODOGRAPH_FIXTURE_UPDATE_JOURNAL") is { Length: > 0 } journal)
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(journal));
            if (document.RootElement.GetProperty("phase").GetString() != "ExecutionPossible") throw new Exception("New DLL constructor ran before durable execution intent.");
            if (Environment.GetEnvironmentVariable("TODOGRAPH_FIXTURE_CONSTRUCTOR_GATE") is { Length: > 0 } gate)
            {
                File.WriteAllText(gate + ".entered", "ExecutionPossible verified before constructor gate");
                while (!File.Exists(gate + ".release")) Thread.Sleep(20);
            }
        }
    }

    public void ConfigureServices(IServiceCollection services)
    {
        FixtureMutationGuard.Configure(services);
        if (LocalState.PluginId == "mutation-consumer") services.AddHostedService<MutationConsumerWorker>();
        services.AddSingleton<LocalState>(); services.AddScoped<LocalRequest>(); services.AddHostedService<FixtureWorker>();
        if (typeof(LocalState).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == "LaunchExport").Value == "engine")
            services.AddSingleton<IApplicationLaunchEngine, FixtureLaunchEngine>();
        if (typeof(LocalState).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == "LaunchExport").Value == "marker")
            services.AddSingleton<IDevelopmentChatFeature, FixtureFeature>();
        if (typeof(LocalState).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == "LaunchExport").Value == "provider")
            services.AddSingleton<IApplicationLaunchProvider, FixtureLaunchProvider>();
        if (LocalState.GuardMode.Length > 0)
        {
            if (LocalState.GuardMode == "keyed") services.AddKeyedScoped<IPluginAssignmentGuard, FixtureGuard>("not-supported");
            else if (LocalState.GuardMode == "singleton") services.AddSingleton<IPluginAssignmentGuard, FixtureGuard>();
            else
            {
                services.AddScoped<IPluginAssignmentGuard, FixtureGuard>();
                if (LocalState.GuardMode == "duplicate") services.AddScoped<IPluginAssignmentGuard, FixtureGuard>();
            }
        }
#if EXPORT_HOST_SERVICE
        services.AddScoped<IPluginProjectContext, ForbiddenContext>();
#endif
    }
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        MutationConsumerCallbacks.Map(routes);
        routes.MapGet("/projects/{projectId:guid}/membership", async (Guid projectId, [FromServices] IGitWorktreeMembershipReader membership,
            [FromServices] IPluginProjectContext projects, CancellationToken token) =>
        {
            var value = await membership.ReadAsync(await projects.RepositoryAsync(projectId, token), token);
            return Results.Text(value.State + "|" + value.Worktrees.Single().Directory);
        });
        routes.MapGet("/projects/{projectId:guid}/imports", async (Guid projectId, [FromServices] IChatSessions sessions,
            [FromServices] IConfiguration configuration, CancellationToken token) =>
            Results.Text((await sessions.GetAsync(projectId, token))!.Title + "|" + configuration["OwnedImportFixture"]));
        routes.MapGet("/projects/{projectId:guid}/import-callback", async (Guid projectId, [FromServices] IReadOnlyChatRuns runs,
            [FromServices] IPluginProjectContext projects, CancellationToken token) =>
        {
            var directory = await projects.RepositoryAsync(projectId, token);
            var result = await runs.RunAsync(new(projectId, directory, "fixture", "fixture", "fixture", "fixture", "fixture/model", null, true),
                () => File.WriteAllTextAsync(Path.Combine(directory, "import-callback"), LocalState.Version, token), () => Task.CompletedTask, token);
            return Results.Text(result);
        });
#if UNSAFE_BINDING
        routes.MapGet("/projects/{projectId:guid}/version", async (Guid projectId, LocalRequest request, CancellationToken token) =>
#else
        routes.MapGet("/projects/{projectId:guid}/version", async (Guid projectId, [FromServices] LocalRequest request, CancellationToken token) =>
#endif
            Results.Json(await request.ReadAsync(projectId, token), FixtureJson.Default.VersionView));
        routes.MapGet("/projects/{projectId:guid}/hold", async (Guid projectId, [FromServices] LocalRequest request, CancellationToken token) =>
        {
            var view = await request.ReadAsync(projectId, token);
            await request.WaitAsync(projectId, "request", token);
            return Results.Json(view, FixtureJson.Default.VersionView);
        });
        routes.MapGet("/projects/{projectId:guid}/completed", async (Guid projectId, [FromServices] LocalRequest request, HttpContext http, CancellationToken token) =>
        {
            var view = await request.ReadAsync(projectId, token);
            http.Response.OnCompleted(() => request.WaitAsync(projectId, "completed", CancellationToken.None));
            return Results.Json(view, FixtureJson.Default.VersionView);
        });
        routes.MapGet("/unscoped", () => "must be refused for project-owned package");
    }
}
internal sealed class FixtureFeature : IDevelopmentChatFeature;

public sealed class LocalState
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public static string Version => typeof(LocalState).Assembly.GetName().Version!.ToString();
    public static string PluginId => typeof(LocalState).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == "PluginId").Value!;
    public static Guid ProjectId => Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static string GuardMode => typeof(LocalState).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == "GuardExport").Value ?? "";
}

public sealed class FixtureGuard(IPluginProjectContext projects) : IPluginAssignmentGuard, IAsyncDisposable
{
    private readonly string scopeId = Guid.NewGuid().ToString("N");
    private string? directory;
    private Guid requestId;
    private bool failDispose;
    private bool holdDispose;
    public string PluginId => LocalState.GuardMode == "wrong-id" ? "foreign-plugin" : LocalState.PluginId;
    public string Contract => LocalState.GuardMode == "empty-contract" ? "" : LocalState.GuardMode == "changed-contract" ? "Owned guard contract v2" : "Owned guard contract v1";
    public async Task ValidateAsync(Guid projectId, ApprovedPluginAssignment request, bool beforeSubmission, CancellationToken token)
    {
        directory = await projects.RepositoryAsync(projectId, token); requestId = request.RequestId;
        request.Context["guardTouched"] = scopeId;
        await File.WriteAllTextAsync(Path.Combine(directory, "guard." + requestId + ".entered"), scopeId + "|" + LocalState.Version + "|" + beforeSubmission, token);
        if (request.Instruction == "hold")
            while (!File.Exists(Path.Combine(directory, "guard." + requestId + ".release"))) await Task.Delay(20, token);
        if (request.Instruction == "throw") throw new FixtureGuardException("Owned private guard failure");
        if (request.Instruction == "cancel") throw new OperationCanceledException("Owned private cancellation", token);
        failDispose = request.Instruction == "dispose-failure";
        holdDispose = request.Instruction == "hold-dispose";
    }
    public async ValueTask DisposeAsync()
    {
        if (holdDispose)
        {
            await File.WriteAllTextAsync(Path.Combine(directory!, "guard." + requestId + ".disposing"), scopeId);
            while (!File.Exists(Path.Combine(directory!, "guard." + requestId + ".release"))) await Task.Delay(20);
        }
        if (directory is not null) await File.WriteAllTextAsync(Path.Combine(directory, "guard." + requestId + ".disposed"), scopeId);
        if (failDispose) throw new FixtureGuardException("Owned private dispose failure");
    }
}
public sealed class FixtureGuardException(string message) : Exception(message);
public sealed class LocalRequest(LocalState state, IPluginProjectContext projects)
{
    private readonly string id = Guid.NewGuid().ToString("N");
    public async Task<VersionView> ReadAsync(Guid projectId, CancellationToken token)
    {
        var directory = await projects.RepositoryAsync(projectId, token);
        return new(LocalState.Version, state.Id, id, await File.ReadAllTextAsync(Path.Combine(directory, "intent.txt"), token));
    }
    public async Task WaitAsync(Guid projectId, string action, CancellationToken token)
    {
        var directory = await projects.RepositoryAsync(projectId, token);
        await File.WriteAllTextAsync(Path.Combine(directory, state.Id + "." + action + ".entered"), "owned fixture", token);
        while (!File.Exists(Path.Combine(directory, state.Id + "." + action + ".release"))) await Task.Delay(20, token);
    }
}
public sealed record VersionView(string DllVersion, string SingletonId, string ScopeId, string PersistentState);
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(VersionView))]
internal partial class FixtureJson : JsonSerializerContext;

public sealed class FixtureWorker(IServiceScopeFactory scopes, LocalState state) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var projectId = LocalState.ProjectId;
        if (!services.GetRequiredService<IPluginProjectScope>().Allows(LocalState.PluginId, projectId)) return;
        var availability = services.GetRequiredService<IPluginProjectAvailability>();
        var settings = services.GetRequiredService<IPluginProjectSettings>();
        while ((await settings.DisabledAsync(projectId, stoppingToken)).Contains(LocalState.PluginId) ||
            !await availability.EnabledAsync(LocalState.PluginId, projectId, stoppingToken)) await Task.Delay(20, stoppingToken);
        var directory = await services.GetRequiredService<IPluginProjectContext>().RepositoryAsync(projectId, stoppingToken);
        await File.WriteAllTextAsync(Path.Combine(directory, state.Id + ".worker.started"), LocalState.PluginId, stoppingToken);
        try { await Task.Delay(Timeout.Infinite, stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(directory, state.Id + ".worker.stopping"), "stopping");
            while (File.Exists(Path.Combine(directory, state.Id + ".worker.pause")) && !File.Exists(Path.Combine(directory, state.Id + ".worker.release"))) await Task.Delay(20);
            await File.WriteAllTextAsync(Path.Combine(directory, state.Id + ".worker.stopped"), "stopped");
        }
    }
}
#if EXPORT_HOST_SERVICE
public sealed class ForbiddenContext : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => throw new Exception("must never replace host capability");
    public Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token) => throw new Exception("must never replace host capability");
}
#endif
