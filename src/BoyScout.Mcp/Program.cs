using BoyScout.Mcp;
using BoyScout.Mcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var context = new McpProjectContext(Environment.CurrentDirectory,
    Shared: string.Equals(Environment.GetEnvironmentVariable("BOY_SCOUT_MCP_SHARED"), "true", StringComparison.OrdinalIgnoreCase));
Environment.CurrentDirectory = Path.GetPathRoot(AppContext.BaseDirectory)!;
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.Logging.ClearProviders(); builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services.AddSingleton(context);
builder.Services.AddSingleton<ScoutApiClient>();
builder.Services.AddMcpServer(options => options.ServerInstructions =
    "Boy Scout is an optional TodoGraph plugin. Always pass the caller's absolute project path to add and filtered list. " +
    "The HTTP API enforces project ownership/disabled. No SQLite or CLI fallback exists. " +
    "When TodoGraph/plugin is unavailable, preserve the observation and explain the required connection/settings; do not claim it was recorded. " +
    "A report or AI conclusion never authorizes fixing it. Only a human accepts/plans/dismisses observations.")
    .WithStdioServerTransport().WithTools<BoyScoutReportTools>();
await builder.Build().RunAsync();
