using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Repositories;

if (!OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("This smoke exercises Windows drive, UNC and extended paths.");

var examples = new (string Input, string Expected)[]
{
    (@"C:\\projects\\service-management", @"C:\projects\service-management"),
    (@"C:\Рабочие проекты\\my-project", @"C:\Рабочие проекты\my-project"),
    (@"C:/projects//my-project", @"C:\projects\my-project"),
    (@"C:\projects\my-project", @"C:\projects\my-project"),
    (@"\\server\share\\my-project", @"\\server\share\my-project"),
    (@"\\?\C:\projects\my-project", @"\\?\C:\projects\my-project"),
    (@"\\?\UNC\server\share\my-project", @"\\?\UNC\server\share\my-project"),
};

var options = new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite("Data Source=:memory:").Options;
await using var db = new TodoGraphDbContext(options);
await db.Database.OpenConnectionAsync();
await db.Database.MigrateAsync();
var projects = new EfProjectRepository(db);
var runs = new EfProcessRunRepository(db);
var definitions = new EfProcessRepository(db);
var definition = TodoGraph.Domain.Processes.Process.Create("Path normalization", "Wait for a reply");
definition.SetOpenCodeProfile("openai/gpt-6.1-sol", "Path fixture instructions", null);
await definitions.AddAsync(definition, default);

foreach (var (input, expected) in examples)
{
    var project = Project.Create("Path fixture", input);
    Check(project.FullPath == expected, $"New project path: {project.FullPath}; expected: {expected}");
    var task = project.CreateTask("Path fixture task", []);
    task.SetWorktree(input, "feature/path-fixture");
    Check(task.WorktreePath == expected, "Worktree path was not normalized.");
    task.StartProcess(definition);
    task.CompleteCurrentProcessStage(new(null, null, "Confirm the path", "Waiting", null));
    await projects.AddAsync(project, default);
    await runs.SaveAsync(task.Id, task.CurrentProcessRun!, default);
    db.ChangeTracker.Clear();

    var stored = await db.Database.SqlQuery<string>($"SELECT FullPath AS Value FROM projects WHERE Id = {project.Id}").SingleAsync();
    Check(stored == expected, "New project stored duplicate path separators.");

    // Simulate an existing row written before normalization, without passing through domain creation.
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE projects SET FullPath = {input} WHERE Id = {project.Id}");
    var listed = (await projects.ListAsync(default)).Single(item => item.Id == project.Id);
    Check(ProjectDto.From(listed).FullPath == expected, "Project list exposed a legacy escaped path.");
    var loaded = await projects.GetByIdAsync(project.Id, default);
    Check(ProjectDto.From(loaded!).FullPath == expected, "Project details exposed a legacy escaped path.");
    Check((await projects.ListRepositoryAndWorktreeDirectoriesAsync(default)).All(item => item == Path.GetFullPath(item)),
        "OpenCode directory catalog exposed a noncanonical path.");
    var inbox = (await runs.ListInboxEntriesAsync(default)).Single(item => item.ProjectId == project.Id);
    Check(inbox.ProjectDirectory == expected, "Inbox exposed a legacy escaped path.");
    db.ChangeTracker.Clear();
    Console.WriteLine($"PASS project creation/storage, legacy list/details, directory catalog, worktree and Inbox: {expected}");
}

try
{
    Project.Create("Invalid", @"relative\path");
    throw new InvalidOperationException("Relative project paths must still be rejected.");
}
catch (ArgumentException) { }

Console.WriteLine("PASS Windows path normalization, preserved UNC/extended roots and relative-path validation.");

using var transport = new LegacyOpenCodePaths();
using var http = new HttpClient(transport);
var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
var nativeInbox = await client.ListPendingInboxItemsAsync([@"C:\\projects\\service-management"], default);
Check(nativeInbox.Single().ProjectDirectory == @"C:\projects\service-management", "Native Inbox exposed an escaped session path.");
Check(transport.PermissionQueries == 1, "Equivalent OpenCode paths were not deduplicated after normalization.");
await client.ReplyToPermissionAsync("per_path", @"C:\\projects\\service-management", "once", default);
Check(transport.ReplyDirectory == @"C:\projects\service-management", "Native reply used an escaped directory.");
Console.WriteLine("PASS native OpenCode project/session paths, canonical query directories and permission reply.");

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class LegacyOpenCodePaths : HttpMessageHandler
{
    public int PermissionQueries { get; private set; }
    public string? ReplyDirectory { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var directory = Uri.UnescapeDataString(uri.Query.TrimStart('?').Split('=', 2).Last());
        object body;
        switch (uri.AbsolutePath)
        {
            case "/project":
                body = new[] { new { id = "project", worktree = @"C:\\projects\\service-management", sandboxes = new[] { @"C:\projects\service-management" } } };
                break;
            case "/permission":
                if (directory != @"C:\projects\service-management") throw new InvalidOperationException("Noncanonical OpenCode query.");
                PermissionQueries++;
                body = new[] { new { id = "per_path", sessionID = "ses_path", permission = "external_directory", patterns = Array.Empty<string>(), always = Array.Empty<string>() } };
                break;
            case "/question": body = Array.Empty<object>(); break;
            case "/session/ses_path": body = new { id = "ses_path", title = "Legacy path", directory = @"C:\\projects\\service-management" }; break;
            case "/permission/per_path/reply": ReplyDirectory = directory; body = true; break;
            default: throw new InvalidOperationException($"Unexpected OpenCode call: {uri}");
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
    }
}
