using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Nodes;

namespace TodoGraph.GitChangesPlugin;

public sealed class ChangesPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<RepositoryReviewPersistence>();
        services.AddScoped<RepositoryReviewDbContext>(provider =>
        {
            var persistence = provider.GetRequiredService<RepositoryReviewPersistence>(); persistence.DemandReady(); return persistence.Open();
        });
        services.AddScoped<RepositoryReviewService>(); services.AddScoped<RepositoryReviewRunner>();
        services.AddHostedService<RepositoryReviewStartup>(); services.AddHostedService<RepositoryReviewWorker>();
        services.AddScoped<CommentWorkflowStore>(); services.AddScoped<CommentWorkflow>();
        services.AddScoped<CommentLineSources>();
        services.AddSingleton<ChangesSnapshots>();
        services.AddHostedService(provider => provider.GetRequiredService<ChangesSnapshots>());
        services.AddScoped<IPluginAssignmentGuard, CommentAssignmentGuard>();
        services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options => options.SerializerOptions.TypeInfoResolverChain.Insert(0, ChangesJsonContext.Default));
        services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options => options.SerializerOptions.TypeInfoResolverChain.Insert(0, RepositoryReviewJsonContext.Default));
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        RepositoryReviewEndpoints.Map(endpoints);
        endpoints.MapGet("/projects/{projectId:guid}/snapshots", async (Guid projectId, string directory, string part, [FromServices] IPluginProjectContext projects, [FromServices] ChangesSnapshots snapshots, CancellationToken token) => snapshots.Observe(projectId, await projects.RepositoryAsync(projectId, token), directory, ValidPart(part)));
        endpoints.MapPost("/projects/{projectId:guid}/snapshots/refresh", async (Guid projectId, [FromBody] RefreshChangesSnapshot request, [FromServices] IPluginProjectContext projects, [FromServices] ChangesSnapshots snapshots, CancellationToken token) => snapshots.Observe(projectId, await projects.RepositoryAsync(projectId, token), request.Directory, ValidPart(request.Part), true));
        endpoints.MapGet("/projects/{projectId:guid}/background", (Guid projectId, [FromServices] ChangesSnapshots snapshots) => snapshots.Watches(projectId));
        endpoints.MapDelete("/projects/{projectId:guid}/background", (Guid projectId, string directory, string part, [FromServices] ChangesSnapshots snapshots) => { snapshots.Forget(projectId, directory, ValidPart(part)); return Results.Ok(); });
        endpoints.MapPost("/projects/{projectId:guid}/line-sources", async (Guid projectId, [FromBody] CommentLineSourceRequest request, [FromServices] CommentLineSources reader, CancellationToken token) => ChangesJson.Result(await reader.ReadAsync(projectId, request, token)));
        endpoints.MapGet("/projects/{projectId:guid}/context", async (Guid projectId, string directory, string comparison, string fileId, string version, int contextLines,
            [FromServices] IPluginProjectContext projects, [FromServices] IGitFileContextReader context, CancellationToken token) =>
        {
            try { return Results.Ok(await context.ReadAsync(await projects.RepositoryAsync(projectId, token), directory, comparison, fileId, new(version, "ContentFingerprint"), contextLines, token)); }
            catch (GitFileContextChangedException error) { return Results.Conflict(new JsonObject { ["code"] = "FileVersionChanged", ["error"] = error.Message }); }
        });
        endpoints.MapGet("/projects/{projectId:guid}/comments/{commentId:guid}/discussion", (Guid projectId, Guid commentId, string directory, [FromServices] CommentWorkflow workflow, CancellationToken token) => workflow.ReadAsync(projectId, commentId, directory, token));
        endpoints.MapPost("/projects/{projectId:guid}/comments/{commentId:guid}/actions", (Guid projectId, Guid commentId, [FromBody] CommentActionRequest request, [FromServices] CommentWorkflow workflow, CancellationToken token) => workflow.ActAsync(projectId, commentId, request, token));
        endpoints.MapPost("/projects/{projectId:guid}/comment-executions/{id:long}/control", (Guid projectId, long id, [FromBody] CommentExecutionControl request, [FromServices] CommentWorkflow workflow, CancellationToken token) => workflow.ControlAsync(projectId, id, request.RequestId, request.Action, request.ExpectedRevision, token));
        endpoints.MapPost("/projects/{projectId:guid}/comments/{commentId:guid}/review", (Guid projectId, Guid commentId, [FromBody] SingleCommentReviewRequest request, [FromServices] RepositoryReviewService reviews, CancellationToken token) =>
            reviews.StartAsync(projectId, commentId, new(request.RequestId, request.ExpectedRevision, request.Model, request.Variant), token));
        endpoints.MapGet("/projects/{projectId:guid}/parent", async (Guid projectId, string directory, [FromServices] IPluginProjectContext projects, [FromServices] IGitParentDiffReader reader, CancellationToken token) =>
            await reader.ReadParentChangesAsync(await projects.RepositoryAsync(projectId, token), directory, token));
        endpoints.MapGet("/projects/{projectId:guid}/state", async (Guid projectId, string directory, [FromServices] IPluginGitChangesReader snapshots, CancellationToken token) =>
        {
            var snapshot = await snapshots.ReadAsync(projectId, directory, token);
            return Results.Json(snapshot);
        });
        endpoints.MapGet("/projects/{projectId:guid}/receipts/{requestId:guid}", async (Guid projectId, Guid requestId, [FromServices] IPluginProjectContext projects, CancellationToken token) =>
        {
            var root = await projects.RepositoryAsync(projectId, token); var common = await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
            var receipt = MutationJournal.Read(PluginGit.DataDirectory(common, "git-changes/" + projectId.ToString("N")), requestId); return receipt is null ? Results.NotFound() : ChangesJson.Result(receipt);
        });
        endpoints.MapPost("/projects/{projectId:guid}/index", async (Guid projectId, [FromBody] ChangeIndex request, [FromServices] IPluginProjectContext projects, [FromServices] IGitWorktreeSummaryReader summaries, [FromServices] IGitWorktreeReader reader, CancellationToken token) =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(90)); token = deadline.Token;
            if (request.Action is not ("stage" or "unstage")) throw new ArgumentException("Нужно stage или unstage.");
            var root = await projects.RepositoryAsync(projectId, token);
            var common = await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
            using var lease = PluginGit.Lease(common); var data = PluginGit.DataDirectory(common, "git-changes/" + projectId.ToString("N"));
            if (MutationJournal.Read(data, request.RequestId) is not null) return MutationJournal.Result(await MutationJournal.Execute(data, request.RequestId, request, _ => throw new InvalidOperationException(), token, ChangesJson.Options), ChangesJson.Options);
            var state = await PluginGit.Observe(projects, summaries, projectId, request.Directory, token);
            if (state.Token != request.ExpectedToken) throw new InvalidOperationException("Index/HEAD изменился. Обновите группы перед переносом.");
            var comparison = request.Action == "stage" ? "Unstaged" : "Staged";
            var snapshot = await reader.ReadChangesAsync(root, state.Directory, comparison, token);
            var file = snapshot.Files.SingleOrDefault(file => file.Id == request.FileId);
            if (snapshot.State != "Ready" || file?.Version is null || file.Version != request.ExpectedVersion) throw new InvalidOperationException("Версия файла изменилась либо недоступна. Обновите группы.");
            if (file.Status == "Conflicted") throw new InvalidOperationException("Сначала разрешите конфликт вручную; перенос конфликтного файла не выполняется.");
            var paths = new[] { file.Path, file.OldPath }.OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            using var edit = new IndexTransaction(state); await edit.Initialize(state.Directory, token);
            var locked = await PluginGit.Observe(projects, summaries, projectId, request.Directory, token);
            if (locked.Token != state.Token) throw new InvalidOperationException("Index изменился до получения index.lock.");
            return MutationJournal.Result(await MutationJournal.Execute(data, request.RequestId, request, async ct =>
            {
                if (request.Action == "stage") await PluginGit.Required(state.Directory, ["add", "--", .. paths], ct, edit.TemporaryIndex);
                else if (state.Head is not null) await PluginGit.Required(state.Directory, ["reset", "-q", state.Head, "--", .. paths], ct, edit.TemporaryIndex);
                else await PluginGit.Required(state.Directory, ["update-index", "--force-remove", "--", .. paths], ct, edit.TemporaryIndex); // index only; never working files.
                var latest = await PluginGit.Observe(projects, summaries, projectId, request.Directory, ct);
                if (latest.Token != state.Token) throw new InvalidOperationException("HEAD/index изменился до сохранения.");
                var observed = await reader.ReadChangesAsync(root, state.Directory, comparison, ct);
                if (observed.Files.SingleOrDefault(x => x.Id == file.Id)?.Version != file.Version) throw new InvalidOperationException("Рабочее содержимое изменилось во время переноса; подготовленный index не установлен.");
                edit.Install(); return new IndexOutcome(state.Directory, request.Action, file.Path, true);
            }, token, ChangesJson.Options), ChangesJson.Options);
        });
    }
    private static string ValidPart(string part) => part is "local" or "parent" ? part : throw new ArgumentException("Выберите local или parent.");
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChangeIndex(Guid RequestId, string Directory, string ExpectedToken, string Action, string FileId, GitDiffVersion ExpectedVersion);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SingleCommentReviewRequest(Guid RequestId, long ExpectedRevision, string Model, string? Variant = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CommentExecutionControl(Guid RequestId, string Action, int ExpectedRevision);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] public sealed record RefreshChangesSnapshot(string Directory, string Part);
