using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GitWorkspaces;
using Inbox;
using SessionManagement;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using TodoGraph.Api;
using TodoGraph.Plugins.Host;

internal static class PluginLifecycleChecks
{
    public static async Task RunAsync(string packages, string database, string output, bool browser, CancellationToken token, int expectedPackages,
        IConfiguration originalConfiguration, PluginImportSnapshotReceipt importReceipt)
    {
        var preservedConfiguration = new[] { "GitChanges:DataDirectory", "Plugins:DataDirectory", "Plugins:ImportSnapshotsDirectory",
            "GitLabComments:DataDirectory", "WorktreeRemovalQueue:DataDirectory" }.ToDictionary(key => key,
                key => originalConfiguration[key] ?? throw new InvalidOperationException("Missing original fixture configuration: " + key), StringComparer.Ordinal);
        var importRoot = PluginImportSnapshotStore.FromConfiguration(originalConfiguration).Root;
        var receiptBytes = await File.ReadAllBytesAsync(importReceipt.ReceiptPath, token);
        Check(File.Exists(Path.Combine(preservedConfiguration["GitChanges:DataDirectory"], "repository-reviews.sqlite")), "Lifecycle requires the original imported owner store, not a fresh replacement");
        var ui = Path.Combine(packages, "late-page"); Directory.CreateDirectory(ui);
        await File.WriteAllTextAsync(Path.Combine(ui, "plugin.json"), """{"id":"late-page","name":"Поздно установленная страница","version":"1.0.0","apiVersion":1,"contributions":[{"slot":"page","entry":"main.js","element":"late-proof-page","order":10}]}""", token);
        await File.WriteAllTextAsync(Path.Combine(ui, "main.js"), "customElements.define('late-proof-page',class extends HTMLElement{connectedCallback(){this.textContent='Независимый пакет подключён без пересборки ядра'}})", token);
        await using (var app = Build())
        {
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            await CheckRetainedImport(app);
            var catalog = await Read(http); Check(Count(catalog) == expectedPackages && !Has(catalog, "git-commit") && Has(catalog, "late-page"), "Disabled package still active or independently added page not loaded");
            Check(Has(catalog, "git-changes"), "Original review owner restarts with its existing store/import binding");
            using var absent = await http.GetAsync("/api/plugins/git-commit/assets/ui/main.js", token); Check(absent.StatusCode == HttpStatusCode.NotFound, "Disabled assets still served after restart");
            using var enabled = await http.PostAsJsonAsync("/api/plugins/git-commit/enabled", new { enabled = true }, token); Check(enabled.IsSuccessStatusCode, "Disabled package cannot be re-enabled");
            Check(!Has(await Read(http), "git-commit"), "Enable applied before required restart");
            await app.StopAsync(token);
        }
        await using (var app = Build())
        {
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            await CheckRetainedImport(app);
            var catalog = await Read(http); Check(Count(catalog) == expectedPackages + 1 && Has(catalog, "git-commit") && Has(catalog, "late-page"), "Re-enabled package did not load on restart");
            Check(Has(catalog, "git-changes"), "Second restart retains the review owner without another import assignment");
            if (browser)
            {
                var start = new System.Diagnostics.ProcessStartInfo("node") { UseShellExecute = false };
                foreach (var arg in new[] { "tests/PluginWorkflowSmoke/lifecycle-browser.mjs", app.Urls.Single(), output }) start.ArgumentList.Add(arg);
                using var process = System.Diagnostics.Process.Start(start)!; await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Independent plugin page Chrome proof failed");
            }
            await app.StopAsync(token);
        }
        await File.WriteAllTextAsync(Path.Combine(output, "plugin-lifecycle.json"), JsonSerializer.Serialize(new { passed = true, disabledRestart = true, reenabledRestart = true, independentPageNoHostRebuild = true,
            configuredDataDirectoriesRetained = true, assignedImportRetained = true, importReceipt.OperationId, captureOnlyReviewSessions = true }), token);
        Console.WriteLine("PASS package lifecycle: disable/restart, enable/restart, new page manifest and JS with unchanged host assemblies/UI bundle.");
        WebApplication Build()
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
            foreach (var setting in preservedConfiguration) builder.Configuration[setting.Key] = setting.Value;
            builder.Services.AddSessionManagement(database).AddGitWorkspaces().AddGitWorkspaceRegistry(database).AddInboxModule(database).AddTodoGraphModule(builder.Configuration, database); builder.Services.RemoveAll<IHostedService>();
            builder.Services.AddPluginSharedLibrary(typeof(Microsoft.EntityFrameworkCore.DbContext), "Microsoft.EntityFrameworkCore", PluginSharedLibraries.PackageVersion(typeof(Microsoft.EntityFrameworkCore.DbContext)));
            builder.Services.AddPluginSharedLibrary(typeof(Microsoft.EntityFrameworkCore.BackingFieldAttribute), "Microsoft.EntityFrameworkCore.Abstractions", PluginSharedLibraries.PackageVersion(typeof(Microsoft.EntityFrameworkCore.BackingFieldAttribute)));
            builder.Services.AddPluginSharedLibrary(typeof(Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions), "Microsoft.EntityFrameworkCore.Relational", PluginSharedLibraries.PackageVersion(typeof(Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions)));
            builder.Services.AddPluginSharedLibrary(typeof(Microsoft.Data.Sqlite.SqliteConnection), "Microsoft.Data.Sqlite.Core", PluginSharedLibraries.PackageVersion(typeof(Microsoft.Data.Sqlite.SqliteConnection)));
            builder.Services.AddSingleton<IChatSessions, CaptureOnlyReviewSessions>();
            builder.Services.AddSingleton<IReadOnlyChatRuns, CaptureOnlyReviewSessions>();
            using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
            var plugins = PluginCatalog.Discover(builder.Services, packages, logger.CreateLogger("Plugins")); var app = builder.Build(); plugins.Map(app);
            app.MapGet("/api/projects", () => Array.Empty<object>());
            app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null });
            app.MapGet("/api/opencode/status", () => new { state = "Connected" });
            var root = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new Microsoft.AspNetCore.Builder.StaticFileOptions { FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(root) });
            app.MapFallback((Microsoft.AspNetCore.Http.HttpContext context) => context.Request.Path.StartsWithSegments("/api") ? (Microsoft.AspNetCore.Http.IResult)Microsoft.AspNetCore.Http.Results.NotFound() : Microsoft.AspNetCore.Http.Results.File(Path.Combine(root, "index.html"), "text/html")); return app;
        }
        async Task CheckRetainedImport(WebApplication app)
        {
            var configuration = app.Services.GetRequiredService<IConfiguration>();
            Check(preservedConfiguration.All(setting => configuration[setting.Key] == setting.Value), "Restart preserves every original fixture data directory");
            var imports = app.Services.GetRequiredService<PluginImportSnapshotStore>();
            Check(imports.Root == importRoot && imports.Root == new PluginImportSnapshotStore(database).Root, "Restart uses the same canonical fixture snapshot store");
            // Global source/recipient IDs are addressed fixture data. No export,
            // AssignAsync or receipt writes occur on either restart.
            var retainedInfo = await imports.DescribeAsync("git-changes", null, importReceipt.Info.ImportId, token);
            var retainedReceiptBytes = await File.ReadAllBytesAsync(importReceipt.ReceiptPath, token);
            Check(retainedInfo == importReceipt.Info && receiptBytes.SequenceEqual(retainedReceiptBytes),
                "Original snapshot descriptor and immutable operation receipt survive restart byte-exact");
            Check(app.Services.GetService<IPluginImportSnapshots>() is null, "Restart has no ambient root snapshot caller/fake");
            Check(app.Services.GetRequiredService<IChatSessions>() is CaptureOnlyReviewSessions && app.Services.GetRequiredService<IReadOnlyChatRuns>() is CaptureOnlyReviewSessions,
                "Private review workers retain capture-only session seams instead of reaching the native provider");
        }
        async Task<JsonElement> Read(HttpClient http) => (await http.GetFromJsonAsync<JsonElement>("/api/plugins", token)).Clone();
    }
    private static int Count(JsonElement catalog) => catalog.GetProperty("plugins").GetArrayLength();
    private static bool Has(JsonElement catalog, string id) => catalog.GetProperty("plugins").EnumerateArray().Any(item => item.GetProperty("id").GetString() == id);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
