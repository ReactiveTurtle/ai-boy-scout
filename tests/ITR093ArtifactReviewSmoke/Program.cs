using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Projects;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

var root = Path.Combine(args[0], $"artifact-review-{Guid.NewGuid():N}");
Directory.CreateDirectory(root);
try
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "smoke.db"));
    builder.Services.AddSignalR();
    builder.Services.AddSingleton<IProjectFolderPicker, WindowsProjectFolderPicker>();
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<ProcessRunStopper>();
    var transport = new ReviewTransport();
    using var openCodeHttp = new HttpClient(transport);
    var openCode = new OpenCodeSessionClient(openCodeHttp, Options.Create(new OpenCodeServerOptions()));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(openCode);
    await using var app = builder.Build();
    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.MapProcessEndpoints();
    app.MapProcessRunEndpoints();
    app.MapProjectEndpoints();
    app.MapGet("/api/inbox", () => Array.Empty<object>());
    app.MapGet("/__fixture/state", () => new { revisionStarted = transport.RevisionStarted.Task.IsCompleted });
    app.MapPost("/__fixture/release-revision", () => { transport.ReleaseRevision.TrySetResult(); return Microsoft.AspNetCore.Http.Results.Ok(); });
    app.MapFallbackToFile("index.html");

    var project = Project.Create("Artifact review smoke", root);
    var process = Definition.Create("Internal artifact review before GitLab", "review-fixture");
    process.SetOpenCodeProfile("test/model", "Use current instructions and project skills. Publish Markdown results for internal review before GitLab.", null);
    process.Blocks[0].UpdateStageTitle(process.Blocks[0].Stages[0].Id, "Внутреннее ревью артефактов");
    process.Blocks[0].AddStage("GitLab — следующий шаг", "gitlab-later-fixture");
    var task = project.CreateTask("Prepare and review a Markdown plan", []);
    task.StartProcess(process);
    var oldRun = task.CurrentProcessRun!;
    // Upgrade a populated prior schema containing both a run and a published artifact.
    var migrationTask = project.CreateTask("Existing published result", []);
    migrationTask.StartProcess(process);
    migrationTask.CompleteCurrentProcessStage(new ProcessStageResult(null, null, "Review the existing artifact", "Published before migration", null)
    { Artifacts = [new ProcessArtifactResult("Existing.md", "    preserve leading code indentation\n")] });
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await db.GetService<IMigrator>().MigrateAsync("20261106182914_AddProcessRunRevisions");
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        await runs.SaveAsync(task.Id, oldRun, CancellationToken.None);
        await runs.SaveAsync(migrationTask.Id, migrationTask.CurrentProcessRun!, CancellationToken.None);
        var legacyStages = ProcessTemplateLoader.CreateDefault().Blocks[0].Stages.Where(item => item.Title != "Внутреннее ревью артефактов").ToArray();
        var legacyDefault = Definition.Create("Existing standard process", legacyStages[0].Instructions);
        legacyDefault.MarkAsDefault();
        legacyDefault.SetOpenCodeProfile("test/model", "Preserve the configured common prompt", null);
        var legacyBlock = legacyDefault.Blocks[0];
        legacyBlock.UpdateStageTitle(legacyBlock.Stages[0].Id, legacyStages[0].Title);
        foreach (var stage in legacyStages.Skip(1))
            legacyBlock.AddStage(stage.Title, stage.Instructions, stage.Title switch
            {
                "Создание worktree" => ProcessStageRole.WorktreeSetup,
                "Исправления по GitLab review" => ProcessStageRole.GitLabReviewFix,
                "Локальный коммит по GitLab review" => ProcessStageRole.GitLabReviewCommit,
                _ => ProcessStageRole.Standard,
            });
        var preservedIds = legacyBlock.Stages.Select(item => item.Id).ToArray();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(legacyDefault, CancellationToken.None);
        await db.Database.MigrateAsync();
        await BuiltInDefaultProcessSeeder.SeedAsync(db);
        Check(legacyBlock.Stages.Count == 10 && preservedIds.All(id => legacyBlock.Stages.Any(item => item.Id == id)) &&
              legacyBlock.Stages[6].Title == "Внутреннее ревью артефактов" && legacyBlock.Stages[7].Title == "Запрос GitLab merge request" &&
              legacyDefault.OpenCodePrompt == "Preserve the configured common prompt" && legacyBlock.Stages.All(item => item.Role == ProcessStageRole.Standard),
            "Legacy standard-process conversion did not insert internal review before MR while preserving existing identities/profile.");
        await BuiltInDefaultProcessSeeder.SeedAsync(db);
        Check(legacyBlock.Stages.Count == 10, "Restart duplicated the internal review Stage.");
        var migrated = (await runs.GetForProjectTaskAsync(migrationTask.Id, CancellationToken.None))!;
        Check(migrated.Artifacts.Single().Content == "    preserve leading code indentation\n", "Migration or Markdown publication rewrote existing content.");
        var added = await scope.ServiceProvider.GetRequiredService<ArtifactReviewHandler>().AddAsync(project.Id, migrationTask.Id, migrated.Id,
            migrated.Artifacts.Single().Id, "A comment after upgrading", null, CancellationToken.None);
        Check(added is not null, "The new comment table cannot reference a previously published artifact.");
    }
    var templateTitles = ProcessTemplateLoader.CreateDefault().Blocks[0].Stages.Select(item => item.Title).ToArray();
    var internalReviewIndex = Array.IndexOf(templateTitles, "Внутреннее ревью артефактов");
    Check(internalReviewIndex >= 0 && internalReviewIndex < Array.IndexOf(templateTitles, "Запрос GitLab merge request"),
        "The default template does not put internal review before GitLab.");
    var versionDefinition = Definition.Create("Version invariants", "first");
    versionDefinition.SetOpenCodeProfile("test/model", "Publish results", null);
    versionDefinition.Blocks[0].AddStage("second");
    versionDefinition.Blocks[0].AddStage("third");
    var versionTask = Project.Create("Version invariant fixture", root).CreateTask("A document", []);
    versionTask.StartProcess(versionDefinition);
    versionTask.CompleteCurrentProcessStage(new ProcessStageResult(null, null, null, "First version", null)
    { Artifacts = [new ProcessArtifactResult("Document.md", "# Version one")] });
    var versionRun = versionTask.CurrentProcessRun!;
    var versionOneId = versionRun.Artifacts.Single().Id;
    versionTask.CompleteCurrentProcessStage(new ProcessStageResult(null, null, null, "Second version", null)
    { Artifacts = [new ProcessArtifactResult("Document.md", "# Version two", versionOneId)] });
    var thirdExecution = versionRun.CurrentStageExecutionId;
    try
    {
        versionTask.CompleteCurrentProcessStage(new ProcessStageResult("Must not mutate the title", null, null, "Invalid branch", null)
        { Artifacts = [new ProcessArtifactResult("Document.md", "# Invalid stale replacement", versionOneId)] });
        throw new Exception("A superseded artifact accepted a second replacement.");
    }
    catch (ArgumentException) { }
    Check(versionRun.Artifacts.Count == 2 && versionTask.Title is null && versionRun.CurrentStageExecutionId == thirdExecution && versionRun.TaskLog.Count == 2,
        "An invalid revision partially mutated task metadata, artifacts, logs or execution.");
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var endpoint = $"/api/projects/{project.Id}/tasks/{task.Id}/process-runs/{oldRun.Id}";
    using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), openCode,
        app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    await worker.StartAsync(CancellationToken.None);
    try
    {
        await Until(async () => (await Run()).Status == ProcessRunStatus.WaitingForUser);
        var initial = await Run();
        var original = initial.Artifacts.Single(item => item.Kind == ProcessArtifactKind.Markdown);
        transport.FirstArtifactId = original.Id;
        var executionId = initial.CurrentStageExecutionId!.Value;
        var reviewSession = initial.StageExecutions.Single().OpenCodeChat!.SessionId;
        Check(original.Content == ReviewTransport.InitialMarkdown, "LLM Markdown was changed during publication.");
        Check((await caller.PostAsJsonAsync($"{endpoint}/artifacts/{original.Id}/comments", new { text = " " })).StatusCode == HttpStatusCode.BadRequest,
            "An empty comment was accepted.");
        Check((await caller.PostAsJsonAsync($"{endpoint}/artifacts/{Guid.NewGuid()}/comments", new { text = "Foreign artifact" })).StatusCode == HttpStatusCode.NotFound,
            "A missing artifact accepted a comment.");
        Check((await caller.GetAsync($"/api/projects/{Guid.NewGuid()}/tasks/{task.Id}/process-runs/{oldRun.Id}/artifact-comments")).StatusCode == HttpStatusCode.NotFound,
            "A mismatched project leaked comments.");
        Check((await caller.PostAsJsonAsync($"{endpoint}/artifact-review", new { stageExecutionId = Guid.NewGuid(), commentIds = new[] { Guid.NewGuid() } })).StatusCode == HttpStatusCode.Conflict,
            "A stale Stage accepted review submission.");
        Check((await caller.PostAsJsonAsync($"{endpoint}/artifact-review", new { stageExecutionId = executionId, commentIds = Array.Empty<Guid>() })).StatusCode == HttpStatusCode.BadRequest,
            "An empty review submission was accepted.");
        Check((await caller.PostAsJsonAsync($"{endpoint}/artifact-review", new { stageExecutionId = executionId, commentIds = new[] { Guid.NewGuid() } })).StatusCode == HttpStatusCode.BadRequest,
            "A foreign comment was accepted.");

        if (args.Length > 1) await Browser("review", original.Id);
        else
        {
            var comment = (await (await caller.PostAsJsonAsync($"{endpoint}/artifacts/{original.Id}/comments", new { text = "Add boundary cases to the plan" })).Content.ReadFromJsonAsync<ArtifactCommentDto>())!;
            Check((await Run()).Status == ProcessRunStatus.WaitingForUser, "Adding a comment automatically resumed the Stage.");
            Check((await caller.PostAsJsonAsync($"{endpoint}/artifact-review", new { stageExecutionId = executionId, commentIds = new[] { comment.Id } })).IsSuccessStatusCode,
                "Review submission failed.");
            await transport.RevisionStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check((await caller.PostAsJsonAsync($"{endpoint}/artifacts/{original.Id}/comments", new { text = "A note while the model is working" })).IsSuccessStatusCode,
                "Commenting during model execution failed.");
            transport.ReleaseRevision.TrySetResult();
            await Until(async () => (await Run()).Status == ProcessRunStatus.WaitingForUser && (await Run()).Artifacts.Count == 2);
            Check((await caller.PostAsJsonAsync($"/api/projects/{project.Id}/tasks/{task.Id}/process-run/user-response", new { response = "The internal review is complete; continue to GitLab" })).IsSuccessStatusCode,
                "Review acceptance response failed.");
            await Until(async () => (await Run()).Status == ProcessRunStatus.Completed);
        }

        var completed = await Run();
        var markdown = completed.Artifacts.Where(item => item.Kind == ProcessArtifactKind.Markdown).ToArray();
        var revised = markdown.Single(item => item.SourceArtifactId == original.Id);
        var savedComments = (await caller.GetFromJsonAsync<ArtifactCommentDto[]>($"{endpoint}/artifact-comments"))!;
        Check(markdown.Length == 2 && markdown.Single(item => item.Id == original.Id).Content == ReviewTransport.InitialMarkdown && revised.Content.Contains("Boundary cases"),
            "Review overwrote the old artifact or lost its revision link.");
        Check(savedComments.Length == 2 && savedComments.All(item => item.ArtifactId == original.Id),
            "The worker lost or moved a comment posted during revision.");
        Check(completed.StageExecutions.Count == 2 && completed.StageExecutions[0].OpenCodeChat!.SessionId == reviewSession &&
              completed.TaskLog.Count(item => item.Kind == ProcessRunLogEntryKind.UserComment) == 2 &&
              transport.PromptInstructions.SequenceEqual(new[] { "review-fixture", "review-fixture", "review-fixture", "gitlab-later-fixture" }),
            "The review changed chat/Stage or advanced to GitLab before explicit user continuation.");
        Check(transport.UserMessages.Any(text => text.Contains("Add boundary cases to the plan") && text.Contains(original.Id.ToString()) && text.Contains(ReviewTransport.InitialMarkdown)),
            "The model did not receive the authoritative comment and its exact Markdown version.");
        Check(transport.Contexts.Any(text => text.Contains(revised.Id.ToString()) && text.Contains("A note while the model is working")),
            "The next Stage did not receive artifacts/comments after the review.");
        Check((await caller.PostAsJsonAsync($"{endpoint}/artifact-review", new { stageExecutionId = executionId, commentIds = new[] { savedComments[0].Id } })).StatusCode == HttpStatusCode.Conflict,
            "Review submission restarted a completed run.");

        // Reject artifact-version references outside the run without partially applying results.
        var invalid = Definition.Create("Bad revision", "invalid-revision");
        invalid.SetOpenCodeProfile("test/model", "Return a Markdown result.", null);
        Guid invalidTaskId;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(invalid, CancellationToken.None);
            var repository = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var saved = (await repository.GetByIdAsync(project.Id, CancellationToken.None))!;
            var invalidTask = saved.CreateTask("Invalid reference fixture", []);
            invalidTask.StartProcess(invalid);
            invalidTaskId = invalidTask.Id;
            await repository.SaveChangesAsync(CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(invalidTaskId, invalidTask.CurrentProcessRun!, CancellationToken.None);
        }
        await Until(async () => (await Run(invalidTaskId)).Status == ProcessRunStatus.Blocked);
        Check((await Run(invalidTaskId)).Artifacts.Count == 0, "An invalid revision partially published an artifact.");

        Check((await caller.PutAsJsonAsync($"/api/processes/{process.Id}", new { name = "Next process revision" })).IsSuccessStatusCode,
            "Definition edit failed.");
        var refresh = await caller.PostAsJsonAsync($"/api/projects/{project.Id}/tasks/{task.Id}/process-run/refresh", new { expectedRunId = oldRun.Id });
        Check(refresh.IsSuccessStatusCode, "Refreshing a reviewed run failed.");
        Check((await caller.GetFromJsonAsync<ArtifactCommentDto[]>($"{endpoint}/artifact-comments"))!.Length == 2,
            "Historical run comments were lost after Process refresh.");
        Check((await caller.PostAsJsonAsync($"{endpoint}/artifacts/{original.Id}/comments", new { text = "A stale history write" })).StatusCode == HttpStatusCode.Conflict,
            "A superseded run accepted a stale comment.");
        if (args.Length > 1) await Browser("history", original.Id);
    }
    finally { transport.ReleaseRevision.TrySetResult(); await worker.StopAsync(CancellationToken.None); }
    await app.StopAsync();
    Console.WriteLine("PASS: populated-schema migration, immutable Markdown publication/revision, version-bound comments, explicit same-chat review submission, concurrent comment/worker save, later GitLab Stage ordering, history preservation and invalid/stale/foreign request handling.");

    async Task<ProcessRun> Run(Guid? id = null)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(id ?? task.Id, CancellationToken.None))!;
    }
    async Task Browser(string mode, Guid artifactId)
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/ITR093ArtifactReviewSmoke/browser.cjs", args[1], app.Urls.Single(), project.Id.ToString(), task.Id.ToString(), oldRun.Id.ToString(), artifactId.ToString(), mode })
            start.ArgumentList.Add(argument);
        using var browser = System.Diagnostics.Process.Start(start)!;
        await browser.WaitForExitAsync();
        Check(browser.ExitCode == 0, "Browser Markdown review scenario failed.");
    }
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Directory.Delete(root, recursive: true);
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task Until(Func<Task<bool>> condition)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    while (!await condition()) await Task.Delay(40, timeout.Token);
}

sealed class ReviewTransport : HttpMessageHandler
{
    public const string InitialMarkdown = """
        # План проверки

        - Основной сценарий
        - Повторное выполнение

        | Проверка | Результат |
        | --- | --- |
        | Исходные данные | Готово |

        ```csharp
        Console.WriteLine("review");
        ```

        <img src="/missing-image" onerror="window.__artifactInjected = true" />
        <script>window.__artifactInjected = true</script>
        [Unsafe link](javascript:alert(1))
        """;
    private readonly ConcurrentDictionary<string, List<object>> messages = new();
    private readonly Dictionary<string, string> instructions = [];
    private readonly Dictionary<string, int> prompts = [];
    public Guid FirstArtifactId { get; set; }
    public TaskCompletionSource RevisionStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ReleaseRevision { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public List<string> UserMessages { get; } = [];
    public List<string> Contexts { get; } = [];
    public List<string> PromptInstructions { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Get && path == "/session") return Json(Array.Empty<object>());
        if (request.Method == HttpMethod.Post && path == "/session")
        {
            var id = "ses_" + Guid.NewGuid().ToString("N");
            var directory = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query)["directory"].ToString();
            messages[id] = [];
            return Json(new { id, directory });
        }
        var session = path.Split('/')[2];
        if (request.Method == HttpMethod.Patch || path.EndsWith("/abort")) return Json(true);
        if (request.Method == HttpMethod.Get && path.EndsWith("/message")) return Json(messages[session]);
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var payload = document.RootElement.Clone();
            var id = payload.GetProperty("messageID").GetString()!;
            var text = payload.GetProperty("parts")[0].GetProperty("text").GetString()!;
            UserMessages.Add(text);
            messages[session].Add(new { info = new { id, role = "user" }, parts = payload.GetProperty("parts") });
            if (!path.EndsWith("/prompt_async")) Contexts.Add(text);
            else
            {
                if (!instructions.TryGetValue(session, out var instruction)) instructions[session] = instruction = text;
                prompts[session] = prompts.GetValueOrDefault(session) + 1;
                var count = prompts[session];
                PromptInstructions.Add(instruction);
                object[] artifacts = [];
                string? question = null;
                if (instruction == "review-fixture")
                {
                    if (count == 1)
                    {
                        artifacts = [new { name = "План проверки.md", markdown = InitialMarkdown, replacesArtifactId = (Guid?)null }];
                        question = "Просмотрите Markdown-артефакт и передайте замечания или подтвердите продолжение.";
                    }
                    if (count == 2)
                    {
                        RevisionStarted.TrySetResult();
                        await ReleaseRevision.Task.WaitAsync(cancellationToken);
                        artifacts = [new { name = "План проверки.md", markdown = "# План проверки — исправлено\n\n## Boundary cases\n\n- Пустой ввод\n- Повторная отправка", replacesArtifactId = FirstArtifactId }];
                        question = "Замечания учтены. Проверьте новую версию перед GitLab.";
                    }
                }
                if (instruction == "invalid-revision") artifacts = [new { name = "Invalid.md", markdown = "# Bad revision", replacesArtifactId = Guid.NewGuid() }];
                var result = new { title = (string?)null, description = (string?)null, userPrompt = question,
                    conclusion = $"Instruction {instruction}, response {count}", repeatReason = (string?)null, taskNumber = (string?)null,
                    parentBranch = (string?)null, workingDirectory = (string?)null, artifacts };
                messages[session].Add(new { info = new { id = "answer_" + count, role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
                    parts = new[] { new { type = "text", text = JsonSerializer.Serialize(result) } } });
            }
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected OpenCode call: {request.Method} {request.RequestUri}");
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
