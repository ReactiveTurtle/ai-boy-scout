using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using TodoGraph.Api.Development;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

internal sealed record AssignmentCase(Guid ProjectId, Guid TaskId, Guid OtherTaskId, long SourceId, long OtherSourceId,
    Guid RunId, Guid ExecutionId, string Directory);

internal sealed class Fixture : IAsyncDisposable
{
    public string Root { get; } = Path.GetFullPath(Path.Combine("artifacts", "development-execution", Guid.NewGuid().ToString("N")));
    public FakeBackend Backend { get; } = new();
    public FakeAgent Agent { get; } = new();
    public IOpenCodeSessionClient Native { get; } = DispatchProxy.Create<IOpenCodeSessionClient, NativeProxy>();
    public ServiceProvider Services { get; private set; } = null!;
    public DevelopmentAssignmentDriver Driver => Services.GetRequiredService<DevelopmentAssignmentDriver>();
    public ProcessRunCancellation Operations => Services.GetRequiredService<ProcessRunCancellation>();

    public async Task Initialize(CancellationToken token)
    {
        Directory.CreateDirectory(Root);
        Services = MakeServices();
        await Services.InitializeSessionManagementAsync(token);
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await db.Database.MigrateAsync(token);
        Program.Check(!db.Database.HasPendingModelChanges(), "Execution model matches its migration snapshot");
    }

    public async Task Restart()
    {
        await Services.DisposeAsync();
        Services = MakeServices();
    }

    private ServiceProvider MakeServices() => new ServiceCollection().AddLogging(log => log.SetMinimumLevel(LogLevel.Error))
        .AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(Root, "test.db"))
        .AddSessionManagement(Path.Combine(Root, "test.db"))
        .AddSingleton<ISessionBackend>(Backend).AddSingleton<ISessionTransport, FixtureTransport>()
        .AddSingleton(Native).AddSingleton<IDevelopmentExecutorAgent>(Agent)
        .AddSingleton<ProcessRunCancellation>().AddSingleton<TaskSupplementGate>()
        .AddScoped<TaskSupplementService>().AddScoped<DevelopmentAssignmentStore>()
        .AddSingleton<DevelopmentWorktreeGate>().AddSingleton<DevelopmentExecutionAccess>().AddSingleton<DevelopmentAssignmentDriver>()
        .BuildServiceProvider();

    public async Task<AssignmentCase> NewCase(string name, CancellationToken token)
    {
        var directory = Path.Combine(Root, name); Directory.CreateDirectory(directory);
        await using var scope = Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var process = TodoGraph.Domain.Processes.Process.Create("Assignment execution fixture", "Original Stage constraints; human approvals are separate.");
        process.SetOpenCodeProfile("fixture/model", "Preserve user permissions and work.", null);
        await services.GetRequiredService<IProcessRepository>().AddAsync(process, token);
        var project = Project.Create(name, directory);
        var task = project.CreateTask("Fixture: исполнить отдельное поручение.", []);
        var other = project.CreateTask("Fixture: другой владелец того же каталога.", []);
        task.StartProcess(process); other.StartProcess(process);
        await services.GetRequiredService<IProjectRepository>().AddAsync(project, token);
        var runs = services.GetRequiredService<IProcessRunRepository>();
        await runs.SaveAsync(task.Id, task.CurrentProcessRun!, token); await runs.SaveAsync(other.Id, other.CurrentProcessRun!, token);
        var db = services.GetRequiredService<TodoGraphDbContext>();
        TaskSupplementRecord Source(ProjectTask owner) => new() { ProjectId = project.Id, TaskId = owner.Id,
            RunId = owner.CurrentProcessRun!.Id, RequestId = Guid.NewGuid(), Text = "Fixture human instruction, not a native chat message.",
            Source = "TaskChat", Status = "Recorded", CreatedAt = DateTimeOffset.UtcNow };
        var first = Source(task); var second = Source(other); db.TaskSupplements.AddRange(first, second); await db.SaveChangesAsync(token);
        return new(project.Id, task.Id, other.Id, first.Id, second.Id, task.CurrentProcessRun!.Id,
            task.CurrentProcessRun.CurrentStageExecutionId!.Value, directory);
    }

    public async Task<long> Queue(AssignmentCase item, string kind, CancellationToken token, bool other = false)
    {
        var taskId = other ? item.OtherTaskId : item.TaskId;
        await using var scope = Services.CreateAsyncScope();
        var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token))!;
        var saved = await scope.ServiceProvider.GetRequiredService<DevelopmentAssignmentStore>().RecordAsync(item.ProjectId, taskId,
            new(Guid.NewGuid(), other ? item.OtherSourceId : item.SourceId, kind, "Fixture bounded assignment: report the marker check.",
                kind == "Stage" ? run.Id : null, kind == "Stage" ? run.CurrentStageExecutionId : null), token);
        await Driver.QueueAsync(item.ProjectId, taskId, saved.Id, Guid.NewGuid(), token);
        return saved.Id;
    }

    public async Task<bool> Run(AssignmentCase item, CancellationToken token, bool other = false)
    {
        using var operation = Operations.Register(other ? item.OtherTaskId : item.TaskId, token);
        return await Driver.TryRunAsync(item.ProjectId, other ? item.OtherTaskId : item.TaskId, operation, operation.Token);
    }

    public async Task<DevelopmentAssignmentRecord> Row(long id, CancellationToken token)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.AsNoTracking().SingleAsync(item => item.Id == id, token);
    }
    public async Task Change(long id, Action<DevelopmentAssignmentRecord> change, CancellationToken token)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var row = await db.DevelopmentAssignments.SingleAsync(item => item.Id == id, token); change(row); row.Revision++; await db.SaveChangesAsync(token);
    }
    public async Task<ProcessRun> RunState(AssignmentCase item, CancellationToken token)
    {
        await using var scope = Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(item.TaskId, token))!;
    }
    public ValueTask DisposeAsync() => Services.DisposeAsync();
}

internal sealed class FakeBackend : ISessionBackend
{
    public ConcurrentDictionary<string, JsonObject> Sessions { get; } = new();
    public ConcurrentQueue<JsonObject> Payloads { get; } = new();
    public Task<JsonObject> CreateAsync(JsonObject payload, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); Payloads.Enqueue(payload.DeepClone().AsObject());
        var session = payload.DeepClone().AsObject(); var id = "ses_assignment_" + Guid.NewGuid().ToString("N"); session["id"] = id;
        Sessions[id] = session; return Task.FromResult(session.DeepClone().AsObject());
    }
    public Task<JsonObject?> ReadAsync(string id, CancellationToken token) => Task.FromResult(Sessions.TryGetValue(id, out var row) ? row.DeepClone().AsObject() : null);
    public Task<JsonObject?> ReadMessagesAsync(string id, int limit, string? cursor, CancellationToken token) =>
        Task.FromResult<JsonObject?>(new() { ["data"] = new JsonArray() });
}

internal sealed class FixtureTransport(IServiceScopeFactory scopes) : ISessionTransport
{
    public string RegistrationPath => "fixture-only";
    public Uri RegisteredAddress() => new("http://fixture.invalid/");
    public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => throw new NotSupportedException();
    public async Task<IRegisteredChatConnection> ConnectChatAsync(Guid chatId, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        // Fixture-only registered identity lookup; production uses the module's ISessionTransport.
        using var db = new SqliteConnection(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.GetConnectionString());
        await db.OpenAsync(token);
        using var command = db.CreateCommand(); command.CommandText = "SELECT OpenCodeSessionId FROM chats WHERE ChatId = $id";
        command.Parameters.AddWithValue("$id", chatId.ToString().ToUpperInvariant());
        var id = (string?)await command.ExecuteScalarAsync(token) ?? throw new KeyNotFoundException();
        return new Connection(chatId, id);
    }
    public HttpMessageHandler CreateProtocolHandler() => throw new NotSupportedException();
    private sealed class Connection(Guid chatId, string id) : IRegisteredChatConnection
    {
        public HttpClient Client { get; } = new(); public string Version => "fixture"; public int ProcessId => 1;
        public Guid ChatId => chatId; public string NativeSessionId => id;
        public void Dispose() => Client.Dispose();
    }
}

internal sealed class FakeAgent : IDevelopmentExecutorAgent
{
    public ConcurrentDictionary<long, TaskCompletionSource> Holds { get; } = new();
    public ConcurrentDictionary<long, TaskCompletionSource> Started { get; } = new();
    public ConcurrentDictionary<string, string> Answers { get; } = new();
    public ConcurrentDictionary<Guid, bool> NativeActive { get; } = new();
    public ConcurrentQueue<(Guid Chat, string Message, string Contract, string Context)> Calls { get; } = new();
    public HashSet<Guid> FailInterrupt { get; } = [];
    public string? NextAnswer { get; set; }
    public int Interrupts;
    public int Active;
    public int MaxActive;
    public async Task<string> RunAsync(Guid chatId, string messageId, ProcessDto profile, string contract, string context, CancellationToken token)
    {
        Calls.Enqueue((chatId, messageId, contract, context)); NativeActive[chatId] = true;
        using var input = JsonDocument.Parse(context);
        var id = input.RootElement.GetProperty("assignment").GetProperty("id").GetInt64();
        var concurrent = Interlocked.Increment(ref Active); MaxActive = Math.Max(MaxActive, concurrent);
        Started.GetOrAdd(id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
        try
        {
            if (Holds.TryGetValue(id, out var hold)) await hold.Task.WaitAsync(token);
            var result = NextAnswer ?? JsonSerializer.Serialize(new DevelopmentExecutorResult("Completed", "Fixture executor returned a result.", "Controlled transport fixture, not a native tool check."), DevelopmentAssignmentDriver.Json);
            Answers[messageId] = result; return result;
        }
        finally { Interlocked.Decrement(ref Active); }
    }
    public Task<DevelopmentExecutorObservation> ObserveAsync(Guid chatId, string messageId, string directory, CancellationToken token) =>
        Task.FromResult(new DevelopmentExecutorObservation(Answers.GetValueOrDefault(messageId), NativeActive.GetValueOrDefault(chatId)));
    public Task InterruptAsync(Guid chatId, CancellationToken token)
    {
        Interlocked.Increment(ref Interrupts);
        if (FailInterrupt.Contains(chatId)) throw new InvalidOperationException("Fixture native drain not confirmed.");
        NativeActive[chatId] = false; return Task.CompletedTask;
    }
    public TaskCompletionSource Hold(long id)
    {
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Holds[id] = hold; return hold;
    }
    public Task WaitStarted(long id, CancellationToken token) => Started.GetOrAdd(id,
        _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(token);
}

public class NativeProxy : DispatchProxy
{
    public HashSet<string> Busy { get; } = [];
    public int StageCalls;
    public bool AllowLegacy;
    public int LegacyActive;
    public int MaxLegacyActive;
    public TaskCompletionSource LegacyStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource LegacyRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case nameof(IOpenCodeSessionClient.IsSessionWaitingAsync): return Task.FromResult(Busy.Contains((string)args![0]!));
            case nameof(IOpenCodeSessionClient.AbortSessionAsync):
            case nameof(IOpenCodeSessionClient.AbortReviewSessionsAsync): return Task.CompletedTask;
            default:
                Interlocked.Increment(ref StageCalls);
                if (!AllowLegacy) throw new InvalidOperationException("Unexpected legacy native call: " + method.Name);
                return method.Name switch
                {
                    nameof(IOpenCodeSessionClient.CreateStageExecutionSessionAsync) => Task.FromResult(OpenCodeChatReference.Create("ses_ordinary_" + Guid.NewGuid().ToString("N"), "http://fixture/chat")),
                    nameof(IOpenCodeSessionClient.AddTaskLogContextAsync) => Task.FromResult(false),
                    nameof(IOpenCodeSessionClient.UpdateSessionTitleAsync) => Task.CompletedTask,
                    nameof(IOpenCodeSessionClient.PromptStageAsync) => FinishLegacy((CancellationToken)args![^1]!),
                    _ => throw new InvalidOperationException("Unexpected ordinary Stage method: " + method.Name)
                };
        }
    }
    private async Task<ProcessStageResult> FinishLegacy(CancellationToken token)
    {
        var count = Interlocked.Increment(ref LegacyActive); MaxLegacyActive = Math.Max(MaxLegacyActive, count); LegacyStarted.TrySetResult();
        try { await LegacyRelease.Task.WaitAsync(token); return new(null, null, null, "Controlled ordinary Stage completed.", null); }
        finally { Interlocked.Decrement(ref LegacyActive); }
    }
}
