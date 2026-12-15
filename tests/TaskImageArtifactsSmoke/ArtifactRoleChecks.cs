using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Endpoints;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;

internal static class ArtifactRoleChecks
{
    public static async Task RunAsync(HttpClient http, IServiceProvider services, Project project, ProjectTask task, ProcessRun run)
    {
        var prefix = $"/api/projects/{project.Id}/tasks/{task.Id}";
        var input = task.Images.Single();
        var image = run.Artifacts.Single(item => item.Kind == ProcessArtifactKind.Image);
        var markdown = run.Artifacts.Single(item => item.Kind == ProcessArtifactKind.Markdown);
        var imageUrl = prefix + $"/process-runs/{run.Id}/artifacts/{image.Id}/role";
        var inputUrl = prefix + $"/images/{input.Id}/role";
        var before = await http.GetFromJsonAsync<ProcessRunDto>(prefix + "/process-run");
        Check(before!.Artifacts.Single(item => item.Id == image.Id).Role == ArtifactRole.Result && input.Role is null,
            "Published image role was lost on refresh, or legacy input role was inferred from its author.");
        var oldRun = (await Read(services, task.Id))!;
        var revision = oldRun.RecoveryStateRevision();
        Check((await http.PutAsJsonAsync(inputUrl, new ArtifactRoleEndpoints.Request(ArtifactRole.Reference, null))).IsSuccessStatusCode, "Input role assignment failed.");
        Check((await http.PutAsJsonAsync(inputUrl, new ArtifactRoleEndpoints.Request(ArtifactRole.Result, null))).StatusCode == HttpStatusCode.Conflict,
            "Stale input role overwrote a newer classification.");
        Check((await http.PutAsJsonAsync(imageUrl, new ArtifactRoleEndpoints.Request(ArtifactRole.Material, ArtifactRole.Result))).IsSuccessStatusCode,
            "Published image role assignment failed.");
        Check((await http.PutAsJsonAsync(imageUrl.Replace(task.Id.ToString(), Guid.NewGuid().ToString()),
            new ArtifactRoleEndpoints.Request(ArtifactRole.Reference, ArtifactRole.Material))).StatusCode == HttpStatusCode.NotFound, "Role endpoint crossed task ownership.");
        Check((await http.PutAsJsonAsync(imageUrl, new { role = "Unknown", expectedRole = "Material" })).StatusCode == HttpStatusCode.BadRequest,
            "Unknown role accepted.");
        await using (var scope = services.CreateAsyncScope())
        {
            // A worker which loaded the previous role cannot undo an explicit user change.
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, oldRun, default);
        }
        var after = (await Read(services, task.Id))!;
        Check(after.Artifacts.Single(item => item.Id == image.Id).Role == ArtifactRole.Material && after.Status == oldRun.Status &&
            after.TaskLog.SequenceEqual(oldRun.TaskLog) && after.RecoveryStateRevision() != revision,
            "Role assignment was lost, changed stage state/log, or did not invalidate stale recovery evidence.");
        var stageId = after.CurrentStageId ?? after.StageExecutions.Last().StageId;
        after.RequestStop(); after.RecordStopResult(null);
        task.RestoreProcessRun(after);
        task.RestartProcess(after.Snapshot, stageId, "Role copy fixture");
        var copy = task.CurrentProcessRun!;
        Check(copy.Artifacts.Single(item => item.Kind == ProcessArtifactKind.Image).Role == ArtifactRole.Material, "Role did not survive process refresh.");
        await using (var scope = services.CreateAsyncScope())
        {
            var saved = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(project.Id, default))!.Tasks.Single(item => item.Id == task.Id);
            Check(ProjectTaskDto.From(project.Id, saved).Images.Single().Role == ArtifactRole.Reference, "Input role not persisted in SQLite/DTO.");
        }
        // Exercise all three roles and leave a deterministic fixture for the browser.
        Check((await http.PutAsJsonAsync(imageUrl, new ArtifactRoleEndpoints.Request(ArtifactRole.Result, ArtifactRole.Material))).IsSuccessStatusCode, "Result role assignment failed.");
        Check((await http.PutAsJsonAsync(prefix + $"/process-runs/{run.Id}/artifacts/{markdown.Id}/role",
            new ArtifactRoleEndpoints.Request(ArtifactRole.Material, ArtifactRole.Material))).IsSuccessStatusCode, "Markdown role assignment failed.");
        Console.WriteLine("PASS: explicit Reference/Result/Material roles survive SQLite, DTO and refresh; compare-and-set and task ownership protect updates; stale worker cannot overwrite roles or resume stages.");
    }

    private static async Task<ProcessRun?> Read(IServiceProvider services, Guid taskId)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default);
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
