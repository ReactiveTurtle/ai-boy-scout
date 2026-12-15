using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.Endpoints;
using TodoGraph.Application.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Repositories;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");
var output = Path.GetFullPath(Path.Combine("artifacts", "process-graph-editing", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(output);
var builder = WebApplication.CreateBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.ClearProviders().AddSimpleConsole().SetMinimumLevel(LogLevel.Warning);
builder.Services.AddDbContext<TodoGraphDbContext>(options => options.UseSqlite($"Data Source={Path.Combine(output, "test.db")}"));
builder.Services.AddScoped<IProcessRepository, EfProcessRepository>();
builder.Services.AddScoped<ProcessCatalogHandler>();
await using var app = builder.Build();
Guid processId;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.Database.EnsureCreatedAsync();
    var definition = Definition.Create("Проверка понятного редактирования процесса на графе", "Прочитайте требования и уточните ожидаемый результат.");
    definition.SetOpenCodeProfile("fixture/model", "Проверяйте результат до завершения этапа.", "medium");
    definition.Blocks[0].AddStage("Проверка результата", "Сопоставьте фактический результат с требованиями.");
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
    processId = definition.Id;
}
app.MapProcessEndpoints();
app.MapGet("/api/opencode/models", () => new[] { new { id = "fixture/model", providerId = "fixture", name = "Fixture model", variants = new[] { "medium", "high" } } });
app.MapGet("/api/{**rest}", () => Array.Empty<object>());
var webRoot = Path.GetFullPath("src/TodoGraph.Api/wwwroot");
app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(webRoot) });
app.MapFallback(() => Results.File(Path.Combine(webRoot, "index.html"), "text/html"));
await app.StartAsync();
try
{
    var start = new ProcessStartInfo("node") { UseShellExecute = false };
    var positions = args.Contains("--positions");
    var draft = !positions;
    if (draft) await ValidationChecks.Run(app.Urls.Single(), processId);
    start.ArgumentList.Add(positions ? "tests/ProcessGraphEditingSmoke/positions.cjs" : "tests/ProcessGraphEditingSmoke/draft.cjs");
    start.ArgumentList.Add(app.Urls.Single());
    start.ArgumentList.Add(processId.ToString());
    start.ArgumentList.Add(output);
    var uiBase = args.FirstOrDefault(arg => arg.StartsWith("http", StringComparison.Ordinal));
    if (uiBase is not null) start.ArgumentList.Add(uiBase);
    using var browser = System.Diagnostics.Process.Start(start)!;
    await browser.WaitForExitAsync();
    if (browser.ExitCode != 0) throw new Exception("Graph editing browser check failed.");
    Console.WriteLine($"PASS: real process endpoints and isolated SQLite persistence. Evidence: {output}");
}
finally { await app.StopAsync(); }
