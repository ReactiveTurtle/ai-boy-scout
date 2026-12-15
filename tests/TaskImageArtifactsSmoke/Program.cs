using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Application.Projects.Queries;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

var root = Directory.CreateDirectory(Path.Combine("artifacts", "task-image-artifacts", Guid.NewGuid().ToString("N"))).FullName;
var work = Directory.CreateDirectory(Path.Combine(root, "work")).FullName;
var png = Convert.FromBase64String(await File.ReadAllTextAsync("tests/Fixtures/reply-image.png.base64"));
Check(!JsonSerializer.Serialize(new ProcessArtifactResult("Document.md", "# Markdown"), new JsonSerializerOptions(JsonSerializerDefaults.Web)).Contains("\"image\""),
    "Internal normalized image field leaked into the Markdown wire contract.");
await File.WriteAllBytesAsync(Path.Combine(work, "screen.png"), png);
if (args.Length == 2 && args[0] == "--published-prompt")
{
    await PromptImageInstructionsCheck.RunPublishedAsync(work, args[1]);
    return;
}
await File.WriteAllBytesAsync(Path.Combine(root, "outside.png"), png);
Check(StageImageArtifacts.Read(work, "screen.png").ReadValidated().SequenceEqual(png), "Relative image import failed.");
Check(StageImageArtifacts.Read(work, Path.Combine(work, "screen.png")).ContentType == "image/png", "Absolute image import failed.");
Reject(() => StageImageArtifacts.Read(work, "../outside.png"), "Path traversal accepted.");
Check(StageImageArtifacts.Read(work, Path.Combine(root, "outside.png")).ReadValidated().SequenceEqual(png), "Explicit external image was not copied.");
Reject(() => StageImageArtifacts.Read(work, "missing.png"), "Missing image accepted.");
await File.WriteAllTextAsync(Path.Combine(work, "fake.png"), "<svg onload='alert(1)'/>");
Reject(() => StageImageArtifacts.Read(work, "fake.png"), "Active content accepted as PNG.");
await File.WriteAllTextAsync(Path.Combine(root, "outside-fake.png"), "<svg onload='alert(1)'/>");
Reject(() => StageImageArtifacts.Read(work, Path.Combine(root, "outside-fake.png")), "External active content accepted as PNG.");
Reject(() => StageImageArtifacts.Read(work, root), "External directory accepted as an image.");
Reject(() => StageImageArtifacts.Read(work, @"\\server\share\screen.png"), "Network path accepted.");
Reject(() => StageImageArtifacts.Read(work, @"\\?\C:\screen.png"), "Device path accepted.");
await using (var large = File.Create(Path.Combine(work, "large.png"))) large.SetLength(ArtifactImage.MaxBytes + 1L);
Reject(() => StageImageArtifacts.Read(work, "large.png"), "Oversized image accepted.");
Check(ArtifactImage.FromBytes([255, 216, 255, 224]).ContentType == "image/jpeg", "JPEG signature missing.");
Check(ArtifactImage.FromBytes("RIFF0000WEBP"u8.ToArray()).ContentType == "image/webp", "WebP signature missing.");
// Windows junction creation does not require symlink privileges.
if (OperatingSystem.IsWindows())
{
    var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, RedirectStandardOutput = true };
    foreach (var arg in new[] { "/c", "mklink", "/J", Path.Combine(work, "linked"), root }) start.ArgumentList.Add(arg);
    using var junction = System.Diagnostics.Process.Start(start)!;
    await junction.WaitForExitAsync();
    Check(junction.ExitCode == 0, "Could not create security test junction.");
    Reject(() => StageImageArtifacts.Read(work, "linked/outside.png"), "Junction escape accepted.");
    Reject(() => StageImageArtifacts.Read(work, Path.Combine(work, "linked", "outside.png")), "Absolute external junction accepted.");
    Directory.Delete(Path.Combine(work, "linked"));
    Reject(() => StageImageArtifacts.Read(work, Path.Combine(root, "outside.png") + ":stream"), "Alternate data stream accepted.");
    Reject(() => StageImageArtifacts.Read(work, @"C:screen.png"), "Drive-relative path accepted.");
}
var definition = Definition.Create("Картинки", "Проверить изображения");
definition.SetOpenCodeProfile("fixture/model", "Use images", null);
var project = Project.Create("Изображения", work);
var task = project.CreateTask("Открытие изображений", [ProjectTaskImage.Create("Вложение с длинным русским названием для проверки переносов.png", "image/png", png)]);
var unstarted = project.CreateTask("Картинка без процесса", [ProjectTaskImage.Create("До запуска.png", "image/png", png)]);
task.StartProcess(definition);
var run = task.CurrentProcessRun!;
await PromptImageInstructionsCheck.RunAsync(work, run);
if (args.Contains("--prompt-only")) return;
var externalPath = Path.Combine(root, "outside.png");
var transport = new ResultTransport(run.CurrentStageExecutionId!.Value, externalPath);
using var http = new HttpClient(transport);
var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
var result = await client.TryReadCompletedStageResultAsync("ses_image", work, run.CurrentStageExecutionId.Value, null, default);
Check(result?.Artifacts.Count == 2 && result.Artifacts[1].Image?.ContentType == "image/png", "Mixed stage result not parsed.");
Check(result!.Artifacts[0].Role == ArtifactRole.Material && result.Artifacts[1].Role == ArtifactRole.Result, "Explicit artifact roles were not parsed.");
Check(File.Exists(externalPath) && !File.Exists(Path.Combine(work, "outside.png")), "External import moved the source or staged a copy in the worktree.");
task.CompleteCurrentProcessStage(result!);
var image = run.Artifacts.Single(item => item.Kind == ProcessArtifactKind.Image);
Check(ProcessRunDto.From(task.Id, task, run).Artifacts.Single(item => item.Id == image.Id).Content == "", "Image body leaked into polling DTO.");
transport.Artifacts = new[] { new { name = "invalid", imagePath = "screen.png", markdown = "bad" } };
try { await client.TryReadCompletedStageResultAsync("ses_image", work, run.CurrentStageExecutionId ?? image.StageExecutionId!.Value, null, default); throw new Exception("Mixed image/Markdown metadata accepted."); }
catch (InvalidOperationException) { }
transport.Artifacts = new[] { new { name = "invalid role", imagePath = "screen.png", role = "Unknown" } };
try { await client.TryReadCompletedStageResultAsync("ses_image", work, image.StageExecutionId!.Value, null, default); throw new Exception("Unknown role accepted."); }
catch (InvalidOperationException) { }
transport.Artifacts = new[] { new { name = "legacy", imagePath = "screen.png" } };
Check((await client.TryReadCompletedStageResultAsync("ses_image", work, image.StageExecutionId!.Value, null, default))!.Artifacts.Single().Role is null,
    "Legacy image silently acquired a role.");
var boundary = new byte[ArtifactImage.MaxBytes];
png.CopyTo(boundary, 0);
await File.WriteAllBytesAsync(Path.Combine(work, "boundary.png"), boundary);
Check(StageImageArtifacts.Read(work, "boundary.png").ReadValidated().Length == ArtifactImage.MaxBytes, "10 MB boundary rejected.");
transport.Artifacts = Enumerable.Range(0, 3).Select(i => new { name = $"large-{i}.png", imagePath = "boundary.png" }).ToArray();
try { await client.TryReadCompletedStageResultAsync("ses_image", work, image.StageExecutionId!.Value, null, default); throw new Exception("More than 25 MB of images accepted."); }
catch (InvalidOperationException) { }
var builder = WebApplication.CreateBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.SetMinimumLevel(LogLevel.Error);
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "images.db"));
builder.Services.AddSingleton<ProcessRunCancellation>();
builder.Services.AddScoped<ProcessRunStopper>();
builder.Services.AddSingleton<IOpenCodeSessionClient>(client);
builder.Services.Configure<OpenCodeServerOptions>(_ => { });
await using var app = builder.Build();
app.MapProcessRunEndpoints();
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.Database.MigrateAsync();
    Check(!db.Database.HasPendingModelChanges(), "Image addition requires a DB migration.");
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, default);
}
File.Delete(Path.Combine(work, "screen.png"));
File.Delete(externalPath);
await using (var scope = app.Services.CreateAsyncScope())
{
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var restored = (await runs.GetForProjectTaskAsync(task.Id, default))!;
    Check(new ArtifactImage(restored.Artifacts.Last().ContentType, restored.Artifacts.Last().Content).ReadValidated().SequenceEqual(png), "Stored image depends on original file.");
    var timeline = await scope.ServiceProvider.GetRequiredService<ITaskTimelineReader>().ReadPageAsync(project.Id, task.Id, null, 10, default);
    Check(timeline!.Items.SelectMany(item => item.Artifacts).Single(item => item.Artifact.Id == image.Id).Artifact.Content == "", "Timeline leaked base64.");
    // Refresh must preserve the image; the old URL must also continue working in historical chronology.
    task.RestartProcess(definition.CaptureSnapshot(), definition.Blocks[0].Stages[0].Id, "Продолжить");
    await runs.ReplaceAsync(task.Id, run.Id, task.CurrentProcessRun!, default);
}
var current = task.CurrentProcessRun!;
var currentImage = current.Artifacts.Single(item => item.Kind == ProcessArtifactKind.Image);
app.MapGet("/fixture", () => new { projectId = project.Id, taskId = task.Id, unstartedId = unstarted.Id, runId = current.Id, imageId = currentImage.Id });
app.MapGet("/api/projects", () => new[] { new { id = project.Id, name = project.Name, fullPath = project.FullPath } });
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}", async (Guid projectId, Guid taskId, GetProjectTaskQueryHandler handler) => await handler.Handle(projectId, taskId, default));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/images/{imageId:guid}", async (Guid projectId, Guid taskId, Guid imageId, GetProjectTaskImageQueryHandler handler) =>
    await handler.Handle(projectId, taskId, imageId, default) is { } content ? Results.File(content.Content, content.ContentType) : Results.NotFound());
if (args.Contains("--serve"))
{
    var provider = new PhysicalFileProvider(Path.GetFullPath("src/TodoGraph.Api/wwwroot"));
    app.UseStaticFiles(new StaticFileOptions { FileProvider = provider });
    app.MapFallbackToFile("index.html", new StaticFileOptions { FileProvider = provider });
}
await app.StartAsync();
using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
await ArtifactRoleChecks.RunAsync(caller, app.Services, project, task, current);
await ArtifactClassificationChecks.RunAsync(caller, app.Services, work, png);
var prefix = $"/api/projects/{project.Id}/tasks/{task.Id}";
var oldUrl = prefix + $"/process-runs/{run.Id}/artifacts/{image.Id}/image";
var imageUrl = prefix + $"/process-runs/{current.Id}/artifacts/{currentImage.Id}/image";
foreach (var url in new[] { oldUrl, imageUrl })
{
    var response = await caller.GetAsync(url);
    Check(response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "image/png", "Image HTTP type/status incorrect.");
    Check((await response.Content.ReadAsByteArrayAsync()).SequenceEqual(png), "Image HTTP original differs.");
    Check(response.Headers.GetValues("X-Content-Type-Options").Single() == "nosniff", "Missing nosniff.");
}
foreach (var url in new[] { imageUrl.Replace(project.Id.ToString(), Guid.NewGuid().ToString()), imageUrl.Replace(task.Id.ToString(), unstarted.Id.ToString()),
    imageUrl.Replace(current.Id.ToString(), run.Id.ToString()), imageUrl.Replace(currentImage.Id.ToString(), current.Artifacts.First(item => item.Kind == ProcessArtifactKind.Markdown).Id.ToString()) })
    Check((await caller.GetAsync(url)).StatusCode == HttpStatusCode.NotFound, "Wrong task/run/kind image read accepted.");
Console.WriteLine("PASS external absolute image import without worktree copy; path/type/size/junction guards, mixed Markdown, SQLite copy after source deletion, refresh/history, HTTP original and isolation.");
if (args.Contains("--serve"))
{
    Console.WriteLine("FIXTURE " + app.Urls.Single());
    await app.WaitForShutdownAsync();
}
await app.StopAsync();

static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
static void Reject(Action action, string message)
{
    try { action(); }
    catch (InvalidOperationException) { return; }
    throw new Exception(message);
}
sealed class ResultTransport(Guid executionId, string imagePath) : HttpMessageHandler
{
    public object Artifacts = new object[] { new { name = "Evidence.md", markdown = "# Проверка\nТекстовый артефакт не изменился.", role = "Material" }, new { name = "Скриншот.png", imagePath, role = "Result" } };
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var id = OpenCodeSessionClient.StageResultMessageId(executionId, null);
        var result = new { title = (string?)null, description = (string?)null, userPrompt = (string?)null, conclusion = "Картинка опубликована", repeatReason = (string?)null, taskNumber = (string?)null, parentBranch = (string?)null, artifacts = Artifacts };
        object data = request.RequestUri!.AbsolutePath.EndsWith("/message") ? new object[] {
            new { info = new { id, role = "user" }, parts = Array.Empty<object>() },
            new { info = new { id = "answer", role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } }, parts = new[] { new { type = "text", text = JsonSerializer.Serialize(result) } } },
        } : new { };
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(data), Encoding.UTF8, "application/json") });
    }
}
