using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using Definition = TodoGraph.Domain.Processes.Process;

internal static class ArtifactClassificationChecks
{
    public static async Task RunAsync(HttpClient http, IServiceProvider services, string directory, byte[] png)
    {
        var definition = Definition.Create("Artifact clarification", "Classify ambiguous attachments without approving implementation");
        definition.SetOpenCodeProfile("fixture/model", "Preserve permissions", null);
        var project = Project.Create("Classification fixture", directory);
        var task = project.CreateTask("What does this artifact mean?", [ProjectTaskImage.Create("image.png", "image/png", png), ProjectTaskImage.Create("image.png", "image/png", png)]);
        task.StartProcess(definition);
        var run = task.CurrentProcessRun!;
        const string markdown = "# Назначение\n\nПолный исходный документ, не имя файла и не ссылка.";
        task.CompleteCurrentProcessStage(new(null, null, "Каково назначение?", "Source evidence saved", null)
        { Artifacts = [new("Назначение.md", markdown) { DocumentType = ArtifactDocumentType.Supporting }] });
        var originalDocument = run.Artifacts.Single().Id;
        task.SubmitProcessUserResponse("Покажи сами артефакты вместе с вопросом");
        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, default);
        }
        var prefix = $"/api/projects/{project.Id}/tasks/{task.Id}";
        var originalImage = task.Images[0].Id;
        var sourceUrl = prefix + $"/images/{originalImage}";
        await File.WriteAllBytesAsync(Path.Combine(directory, "classification.png"), await http.GetByteArrayAsync(sourceUrl));
        var access = ArtifactRoleInstructions.Describe(http.BaseAddress!.AbsoluteUri, project.Id, task.Id, run.Id);
        Check(access.Contains(http.BaseAddress.GetLeftPart(UriPartial.Authority) + prefix) && access.Contains(run.Id.ToString()) &&
            access.Contains("/images/{imageId}/role") && access.Contains("/artifacts/{artifactId}/role"), "Classification lacks scoped original/role URLs.");
        Check(ArtifactRoleInstructions.Describe(null, project.Id, task.Id, run.Id).Contains("unavailable") &&
            ArtifactRoleInstructions.Describe("https://example.com", project.Id, task.Id, run.Id).Contains("unavailable"), "Unavailable or remote origin was guessed/accepted.");
        var question = await PromptImageInstructionsCheck.ClassificationQuestionAsync(directory, run.CurrentStageExecutionId!.Value, access, originalDocument, markdown);
        task.CompleteCurrentProcessStage(question);
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, default);
        var waiting = (await http.GetFromJsonAsync<ProcessRunDto>(prefix + "/process-run"))!;
        var shownImage = waiting.Artifacts.Single(item => item.Kind == ProcessArtifactKind.Image);
        var shownDocument = waiting.Artifacts.Single(item => item.SourceArtifactId == originalDocument);
        Check(waiting.Status == ProcessRunStatus.WaitingForUser && waiting.CurrentUserPrompt == question.UserPrompt &&
            shownDocument.Content == markdown && shownImage.Role is null && shownDocument.Role is null,
            "Question did not persist full attachments with unknown roles and without implicit approval.");
        Check((await http.GetByteArrayAsync(prefix + $"/process-runs/{run.Id}/artifacts/{shownImage.Id}/image")).SequenceEqual(png), "Question image was not delivered as original bytes.");
        // Simulate the real clarification answer, not an approval action; exercise the URLs described to the agent.
        task.SubmitProcessUserResponse("Это желаемый вид и его описание, не приёмка реализации");
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, default);
        foreach (var url in new[] { sourceUrl + "/role", prefix + $"/process-runs/{run.Id}/artifacts/{originalDocument}/role",
            prefix + $"/process-runs/{run.Id}/artifacts/{shownImage.Id}/role", prefix + $"/process-runs/{run.Id}/artifacts/{shownDocument.Id}/role" })
        {
            Check((await http.PutAsJsonAsync(url, new ArtifactRoleEndpoints.Request(ArtifactRole.Reference, null))).IsSuccessStatusCode, "Clarified role was not persisted.");
            Check((await http.PutAsJsonAsync(url, new ArtifactRoleEndpoints.Request(ArtifactRole.Result, null))).StatusCode == HttpStatusCode.Conflict, "Stale role overwrote clarification.");
        }
        var classified = (await http.GetFromJsonAsync<ProcessRunDto>(prefix + "/process-run"))!;
        Check(classified.Artifacts.All(item => item.Role == ArtifactRole.Reference) && classified.Status == ProcessRunStatus.Running &&
            classified.CurrentStageExecutionId == waiting.CurrentStageExecutionId, "Classification advanced/completed the stage or lost saved roles.");
        await using (var scope = services.CreateAsyncScope())
        {
            var restored = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(project.Id, default))!.Tasks.Single();
            Check(restored.Images.Single(image => image.Id == originalImage).Role == ArtifactRole.Reference &&
                restored.Images.Single(image => image.Id != originalImage).Role is null, "Classification used a filename instead of exact artifact identity.");
        }
        Console.WriteLine("PASS: classification question carries real PNG + complete Markdown through parser/HTTP/SQLite; clarified roles persist on exact originals/displayed editions; no implicit approval or same-name inference.");
    }

    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
