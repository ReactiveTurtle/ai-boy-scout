using SessionManagement;
using GitWorkspaces;
using Inbox;
using ModuleContracts.Inbox;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api;
using TodoGraph.Plugins.Host;
using TodoGraph.AppHost;

if(args is ["configure"]){AInbox.Setup();return;}
if (args.FirstOrDefault() == "plugin-restart-recovery")
{
    Environment.ExitCode = PluginRestartRecovery.Run(args[1..]);
    return; // Read-only proof: no host, provider, database or plugin execution.
}
if (args.FirstOrDefault() == "plugin-import")
{
    Environment.ExitCode = await PluginImportClient.RunAsync(args[1..]);
    return; // No web host, SessionManagement, provider initialization or package DLL loading.
}
if (args.FirstOrDefault() == "plugin-maintenance")
{
    Environment.ExitCode = await PluginMaintenanceClient.RunAsync(Environment.GetEnvironmentVariable("TODOGRAPH_PLUGINS") ?? Path.Combine(AppContext.BaseDirectory, "plugins"), args[1..]);
    return;
}
using var fileLogging = HostFileLogging.StartFromEnvironment();
try
{
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{ Args = args, WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot") });
fileLogging?.Configure(builder.Logging);
var databasePath = Environment.GetEnvironmentVariable("TODO_GRAPH_DB");
databasePath = string.IsNullOrWhiteSpace(databasePath)
    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2", "todo-graph.db")
    : Path.GetFullPath(databasePath);
builder.Services.AddSessionManagement(databasePath);
builder.Services.AddGitWorkspaces();
builder.Services.AddGitWorkspaceRegistry(databasePath);
builder.Services.AddInboxModule(databasePath);
builder.Services.AddTodoGraphModule(builder.Configuration, databasePath);
// The composition host declares compatible infrastructure libraries, not plugin
// implementations. Module APIs do not acquire a dependency on the loader.
builder.Services.AddPluginSharedLibrary(typeof(Microsoft.EntityFrameworkCore.DbContext), "Microsoft.EntityFrameworkCore", PluginSharedLibraries.PackageVersion(typeof(Microsoft.EntityFrameworkCore.DbContext)));
builder.Services.AddPluginSharedLibrary(typeof(Microsoft.EntityFrameworkCore.BackingFieldAttribute), "Microsoft.EntityFrameworkCore.Abstractions", PluginSharedLibraries.PackageVersion(typeof(Microsoft.EntityFrameworkCore.BackingFieldAttribute)));
builder.Services.AddPluginSharedLibrary(typeof(Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions), "Microsoft.EntityFrameworkCore.Relational", PluginSharedLibraries.PackageVersion(typeof(Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions)));
builder.Services.AddPluginSharedLibrary(typeof(Microsoft.Data.Sqlite.SqliteConnection), "Microsoft.Data.Sqlite.Core", PluginSharedLibraries.PackageVersion(typeof(Microsoft.Data.Sqlite.SqliteConnection)));
var verificationWrapper = builder.Configuration["Recovery:VerificationWrapper"] ?? string.Empty;
builder.Services.AddSingleton<TodoGraph.Api.Workshop.IWorkshopDeploymentAdmission>(services =>
    new TodoGraph.Api.Workshop.WorkshopDeploymentAdmission((id, request, token) => HostDeploymentActivity.EnterAsync(
        verificationWrapper, "workshop-authoring-" + request.ToString("N"),
        $"Workshop assignment #{id}: active authoring/MCP/verification. Wait for completion or use Stop in the workshop; do not kill the host.",
        message => services.GetRequiredService<ILoggerFactory>().CreateLogger("WorkshopDeployment").LogInformation("{Message}", message), token)));
using var pluginLogger = LoggerFactory.Create(options =>
{
    if (fileLogging is null) options.AddConsole();
    else fileLogging.Configure(options);
});
var plugins = PluginCatalog.Discover(builder.Services,
    Environment.GetEnvironmentVariable("TODOGRAPH_PLUGINS") ?? Path.Combine(AppContext.BaseDirectory, "plugins"), pluginLogger.CreateLogger("Plugins"));
plugins.AddPluginMaintenance(builder.Services, verificationWrapper);
builder.Services.AddScoped<IInboxFeedSource, TodoGraphInboxFeedSource>();
builder.Services.AddScoped<IInboxRequestResponder, TodoGraphInboxFeedSource>();
var app = builder.Build();
await app.Services.InitializeSessionManagementAsync(CancellationToken.None);
await app.Services.InitializeGitWorkspaceRegistryAsync(CancellationToken.None);
await app.Services.InitializeInboxModuleAsync(CancellationToken.None);
await app.Services.InitializeTodoGraphModuleAsync(CancellationToken.None);
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
app.MapChatSessionEndpoints();
app.MapInboxModule();
app.MapTodoGraphModule();
plugins.Map(app);
app.MapFallback("/api/{**path}", () => Results.NotFound()); // Missing APIs are not SPA pages.
app.MapFallbackToFile("index.html");
app.Run();
}
catch (Exception error) when (fileLogging is not null)
{
    fileLogging.Logger.Fatal(error, "TodoGraph host startup/runtime failed");
    Environment.ExitCode = 1;
}
