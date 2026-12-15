using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;

sealed record Target(Guid TaskId, ProcessRunDto Run, string Route, string Hash);
sealed class Flow(string root, Fixture fixture, bool workspaceMode = false)
{
    public Fixture Fixture { get; set; } = fixture;
    public bool IsWorkspace => workspaceMode;
    public string Database => Path.Combine(root, "test.db");
    public string DirectoryPath => Path.Combine(root, "not-a-git-repository");
    public Guid ProjectId { get; private set; }
    public Guid ProcessId { get; private set; }
    public Guid OtherProcessId { get; private set; }
    public static readonly JsonSerializerOptions Json = RuleReviewJson.Options;
    public async Task InitAsync()
    {
        Directory.CreateDirectory(DirectoryPath);
        await using var scope = Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await db.Database.MigrateAsync(); Check(!db.Database.HasPendingModelChanges(), "Migration/model drift.");
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); var project = Project.Create("Attempt fixture", DirectoryPath);
        ProjectId = project.Id; await projects.AddAsync(project, default);
        var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        var process = TodoGraph.Domain.Processes.Process.Create("Attempt definition", "Implement"); process.SetOpenCodeProfile("fixture/worker", "Worker prompt", null);
        var block = process.Blocks[0]; block.SetStageRules(block.Stages[0].Id, [new("A", "Check A"), new("B", "Check B")]);
        block.AddStage("Next", "Next stage"); ProcessId = process.Id; await definitions.AddAsync(process, default);
        var other = TodoGraph.Domain.Processes.Process.Create("Other definition", "No rules"); other.SetOpenCodeProfile("fixture/worker", "Worker", null);
        OtherProcessId = other.Id; await definitions.AddAsync(other, default);
    }
    public string RunUrl(Guid task) => $"/api/projects/{ProjectId}/{(workspaceMode ? "workspaces" : "tasks")}/{task}/process-run";
    public async Task<Target> NewAsync(Guid? process = null)
    {
        Guid taskId;
        ProcessRunDto? workspaceRun = null;
        await using (var scope = Fixture.Services.CreateAsyncScope())
        {
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); var project = (await projects.GetByIdAsync(ProjectId, default))!;
            if (workspaceMode)
            {
                var directory = Path.Combine(DirectoryPath, "workspace-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
                var workspace = RepositoryWorkspace.Create(ProjectId, DirectoryPath, directory, directory, null); taskId = workspace.Id;
                workspace.SetDescription(0, "Workspace description to pin");
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); db.RepositoryWorkspaces.Add(workspace); await db.SaveChangesAsync();
                workspaceRun = await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().StartAsync(ProjectId, taskId, process ?? ProcessId, default);
            }
            else
            {
                var task = project.CreateTask("Description to pin " + Guid.NewGuid().ToString("N"), [ProjectTaskImage.Create("image.png", "image/png", [1, 2, 3])]);
                taskId = task.Id; await projects.SaveChangesAsync(default);
            }
        }
        var run = workspaceRun;
        if (run is null)
        {
            using var started = await Fixture.Http.PostAsJsonAsync(RunUrl(taskId), new StartProcessRunRequest(process ?? ProcessId), Json);
            Check(started.IsSuccessStatusCode, await started.Content.ReadAsStringAsync()); run = (await started.Content.ReadFromJsonAsync<ProcessRunDto>(Json))!;
        }
        var route = $"/api/projects/{ProjectId}/{(workspaceMode ? "workspaces" : "tasks")}/{taskId}/process-runs/{run.Id}/stage-executions/{run.CurrentStageExecutionId}/rule-checks";
        var plan = await Fixture.Http.GetFromJsonAsync<JsonElement>(route.Replace("/rule-checks", "/rule-plan")); var hash = plan.GetProperty("hash").GetString()!;
        await BodyAsync(await Fixture.Http.PostAsJsonAsync(route, new CreateStageRuleChecksRequest(hash), Json)); return new(taskId, run, route, hash);
    }
    public async Task<CreateStageRuleAttempts> RequestAsync(Target target, params StageRuleSelectedFile[] files)
    {
        var state = RuleReviewJson.Read<StageRuleCheckInputState>(await BodyAsync(await Fixture.Http.GetAsync(target.Route + "/input-state")));
        return new(Guid.NewGuid(), target.Hash, state!.StateHash, "fixture/checker", "high", files);
    }
    public Task<HttpResponseMessage> PostAsync(Target target, CreateStageRuleAttempts request) => Fixture.Http.PostAsJsonAsync(target.Route + "/attempts", request, Json);
    public async Task<string> CreateAsync(Target target, CreateStageRuleAttempts request) => await BodyAsync(await PostAsync(target, request));
    public async Task SqlAsync(string sql) { await using var scope = Fixture.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.ExecuteSqlRawAsync(sql); }
    public async Task AbsentAsync(Guid request)
    {
        await using var scope = Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        Check(!await db.StageRuleAttemptRounds.AnyAsync(row => row.RequestId == request), "Failed operation left a round.");
        Check(!await db.StageRuleCheckAttempts.AnyAsync(row => !db.StageRuleAttemptRounds.Any(round => round.Id == row.RoundId)), "Orphan attempts survived.");
    }
    public async Task EditTaskAsync(Target target)
    {
        await using var scope = Fixture.Services.CreateAsyncScope(); var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        (await projects.GetWorkContextAsync(ProjectId, target.TaskId, default))!.ApplyProcessUpdate("Changed title", "New task description"); await projects.SaveChangesAsync(default);
    }
    public async Task SeedArtifactAsync(Target target)
    {
        await using var scope = Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var id = Guid.NewGuid();
        db.ProcessArtifacts.Add(new() { Id = id, ProcessRunId = target.Run.Id, StageExecutionId = target.Run.CurrentStageExecutionId,
            Kind = ProcessArtifactKind.Markdown, Name = "Evidence document", ContentType = "text/markdown", Content = "# Original evidence", Status = ProcessArtifactStatus.Processed,
            CreatedAt = DateTimeOffset.UtcNow, CompletedAt = DateTimeOffset.UtcNow });
        db.ArtifactComments.Add(new() { Id = Guid.NewGuid(), ProcessRunId = target.Run.Id, ArtifactId = id, Text = "Original comment", StartLine = 1, EndLine = 1, QuotedText = "# Original evidence", CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
    }
    public async Task StopAsync(Target target) { using var response = await Fixture.Http.PostAsync(RunUrl(target.TaskId) + "/stop?expectedRunId=" + target.Run.Id, null); response.EnsureSuccessStatusCode(); }
    public static Guid Id(string body) { using var doc = JsonDocument.Parse(body); return doc.RootElement.GetProperty("id").GetGuid(); }
    public static Guid[] AttemptIds(string body) { using var doc = JsonDocument.Parse(body); return doc.RootElement.GetProperty("attempts").EnumerateArray().Select(item => item.GetProperty("attemptId").GetGuid()).ToArray(); }
    public static async Task<string> BodyAsync(HttpResponseMessage response)
    {
        using (response) { var text = await response.Content.ReadAsStringAsync(); Check(response.IsSuccessStatusCode, $"{response.StatusCode}: {text}"); Check(response.Headers.CacheControl?.NoStore == true, "Cacheable response."); return text; }
    }
    public static async Task StatusAsync(HttpResponseMessage response, HttpStatusCode status)
    { using (response) Check(response.StatusCode == status, $"Expected {status}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}"); }
    public static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
