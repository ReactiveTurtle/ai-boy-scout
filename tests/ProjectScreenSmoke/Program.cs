using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use scripts/invoke-verify.ps1.");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = deadline.Token;
var output = Path.GetFullPath(args.Single());
var candidate = Path.Combine(output, "packages/project-screen");
var packages = Path.Combine(output, "fixture-packages"); Directory.CreateDirectory(packages);
Copy(candidate, Path.Combine(packages, "project-screen"));
var first = Guid.Parse("11111111-1111-1111-1111-111111111111");
var second = Guid.Parse("22222222-2222-2222-2222-222222222222");
await Package("worktree-proof", "Проверяемый каталог worktree", "repository.content", "tg-worktree-proof", first);
await Package("project-extra", "Дополнительный раздел с длинным русским названием", "project.tab", "tg-project-extra", null);
await Package("foreign-extra", "Чужой раздел", "project.tab", "tg-foreign-extra", second);
await Package("long-name", "Длинное название установленного плагина с несколькими словами для проверки переносов и доступности управления", null, null, null);
var settings = new Settings([first, second]);
var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
builder.Services.AddSingleton<IPluginProjectSettings>(settings);
builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects([first, second], output));
using var logs = LoggerFactory.Create(options => options.ClearProviders());
var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
await using var app = builder.Build(); catalog.Map(app);
app.MapGet("/_fixture/chrome-ready", () => Results.Content("""
    <!doctype html><html lang="ru"><meta charset="utf-8"><title>Project screen browser readiness</title>
    <h1>Проверка готовности браузера</h1><p>Простая страница этого же тестового сервера, без TodoGraph и плагинов.</p>
    <button onclick="document.getElementById('ready-state').textContent='Готовность подтверждена'">Подтвердить готовность</button><p id="ready-state" role="status"></p></html>
    """, "text/html; charset=utf-8"));
app.MapGet("/api/projects", () => new[] { first, second }.Select(id => new { id, name = id == first ? "Проверка проекта и его плагинов" : "Второй проект", fullPath = "C:/projects/путь-с-длинным-названием/" + id }));
app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<object>(), nextNotificationsBefore = (long?)null });
app.MapGet("/api/workshop/attention", () => new { items = Array.Empty<object>(), errors = Array.Empty<string>() });
app.Map("/api/{**unknown}", () => Results.NotFound());
var webroot = Path.GetFullPath("src/TodoGraph.Api/wwwroot");
if (!File.Exists(Path.Combine(webroot, "index.html"))) throw new Exception("Host UI assets are absent. Replay never rebuilds or substitutes them automatically.");
using var files = new PhysicalFileProvider(webroot); app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
app.MapFallbackToFile("index.html", new StaticFileOptions { FileProvider = files });
await app.StartAsync(token);
try
{
    await File.WriteAllTextAsync(Path.Combine(output, "fixture.json"), JsonSerializer.Serialize(new { url = app.Urls.Single(), first, second, candidate }), token);
    await HttpPreflight();
    var start = new ProcessStartInfo("node") { UseShellExecute = false };
    foreach (var argument in new[] { "tests/ProjectScreenSmoke/browser.mjs", app.Urls.Single(), first.ToString(), second.ToString(), output }) start.ArgumentList.Add(argument);
    using var browser = Process.Start(start) ?? throw new Exception("Cannot start browser fixture.");
    try { await browser.WaitForExitAsync(token); if (browser.ExitCode != 0) throw new Exception("Project screen Chrome verification failed."); }
    finally { if (!browser.HasExited) { browser.Kill(entireProcessTree: true); await browser.WaitForExitAsync(CancellationToken.None); } }
    await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, actualHost = true, realCandidate = true, installed = false, writes = settings.Writes }), token);
    Console.WriteLine("PASS project-screen real candidate / actual host / visible Chrome; no installation. " + output);
}
finally { await app.StopAsync(CancellationToken.None); }

async Task HttpPreflight()
{
    using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
    budget.CancelAfter(TimeSpan.FromSeconds(60));
    using var handler = new HttpClientHandler { AllowAutoRedirect = false };
    using var http = new HttpClient(handler) { BaseAddress = new Uri(app.Urls.Single()), Timeout = Timeout.InfiniteTimeSpan };
    var reads = new List<object>(); var phase = "starting";
    var receipt = Path.Combine(output, "http-preflight.json");
    async Task Save(bool passed, string? error = null) => await File.WriteAllTextAsync(receipt,
        JsonSerializer.Serialize(new { passed, phase, browserStarted = false, sequential = true, totalBudgetSeconds = 60, requestBudgetSeconds = 15, reads, error }), CancellationToken.None);
    async Task<byte[]> Read(string path, string name, params string[] mediaTypes)
    {
        phase = name; await Save(false); var clock = Stopwatch.StartNew();
        using var requestBudget = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        requestBudget.CancelAfter(TimeSpan.FromSeconds(15));
        int? status = null; string? mediaType = null; byte[]? bytes = null;
        try
        {
            using var response = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, requestBudget.Token);
            status = (int)response.StatusCode; mediaType = response.Content.Headers.ContentType?.MediaType;
            bytes = await response.Content.ReadAsByteArrayAsync(requestBudget.Token);
            if (status != 200 || !mediaTypes.Contains(mediaType, StringComparer.OrdinalIgnoreCase))
                throw new Exception($"HTTP preflight {name}: {status}/{mediaType}, expected 200/{string.Join(", ", mediaTypes)}. Chrome was not started.");
        }
        catch (Exception error)
        {
            reads.Add(new { phase, path, status, mediaType, bytes = bytes?.Length, elapsedMilliseconds = clock.ElapsedMilliseconds,
                sha256 = bytes is null ? null : Convert.ToHexString(SHA256.HashData(bytes)), error = error.ToString() });
            throw;
        }
        reads.Add(new { phase, path, status, mediaType, bytes = bytes.Length, elapsedMilliseconds = clock.ElapsedMilliseconds, sha256 = Convert.ToHexString(SHA256.HashData(bytes)) });
        await Save(false); return bytes;
    }
    try
    {
        var ready = await Read("/_fixture/chrome-ready", "plain-readiness", "text/html");
        if (!Encoding.UTF8.GetString(ready).Contains("<title>Project screen browser readiness</title>", StringComparison.Ordinal))
            throw new Exception("Plain readiness returned an unexpected document.");
        using (var state = JsonDocument.Parse(await Read($"/api/plugins/projects/{first}", "project-settings", "application/json")))
        {
            if (state.RootElement.GetProperty("projectId").GetGuid() != first || !state.RootElement.GetProperty("plugins").EnumerateArray().Any(plugin =>
                plugin.GetProperty("id").GetString() == "project-screen" && plugin.GetProperty("enabled").GetBoolean()))
                throw new Exception("The actual fixture has not enabled the selected screen for its owned project.");
        }
        using (var discovery = JsonDocument.Parse(await Read($"/api/plugin-catalog?projectId={first}", "actual-plugin-catalog", "application/json")))
        {
            if (!discovery.RootElement.GetProperty("slots").EnumerateArray().Any(slot => slot.GetProperty("id").GetString() == "project.content" && slot.GetProperty("context").GetString() == "project"))
                throw new Exception("The actual fixture does not declare project.content/project scope.");
        }
        var document = Encoding.UTF8.GetString(await Read($"/projects/{first}/content", "screen-document", "text/html"));
        var entry = Regex.Match(document, "<script[^>]*src=\"([^\"]+)\"").Groups[1].Value;
        if (entry.Length == 0) throw new Exception("The host UI document has no script entry.");
        var script = new Uri(http.BaseAddress!, entry);
        if (script.Scheme != http.BaseAddress!.Scheme || script.Host != http.BaseAddress.Host || script.Port != http.BaseAddress.Port || script.UserInfo.Length > 0 || script.Fragment.Length > 0)
            throw new Exception("The host UI script is not an owned same-origin resource.");
        await Read(script.PathAndQuery, "host-js-entry", "text/javascript", "application/javascript");
        var bundle = await Read("/api/plugins/project-screen/assets/ui/main.js?v=1.0.0", "selected-package-js", "text/javascript", "application/javascript");
        var original = await File.ReadAllBytesAsync(Path.Combine(candidate, "ui/main.js"), budget.Token);
        if (!SHA256.HashData(bundle).AsSpan().SequenceEqual(SHA256.HashData(original)))
            throw new Exception("Served plugin JS differs from the selected immutable candidate.");
        phase = "completed"; await Save(true);
        Console.WriteLine("PASS sequential full-fixture HTTP preflight before Chrome: readiness, settings/catalog, document, host/plugin JS. " + receipt);
    }
    catch (Exception error) { await Save(false, error.ToString()); throw; }
}

async Task Package(string id, string name, string? slot, string? element, Guid? owner)
{
    var directory = Path.Combine(packages, id); Directory.CreateDirectory(directory);
    var contributions = slot is null ? Array.Empty<object>() : new object[] { new { slot, entry = "main.js", element, order = 20, title = name } };
    await File.WriteAllTextAsync(Path.Combine(directory, "plugin.json"), JsonSerializer.Serialize(new { id, name, version = "1.0.0", apiVersion = 1, contributions }), token);
    if (owner.HasValue) await File.WriteAllTextAsync(Path.Combine(directory, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = owner }), token);
    if (element is not null)
    {
        var script = "customElements.define('ELEMENT',class extends HTMLElement { connectedCallback(){this.innerHTML='<section><h2>CONTENT</h2><label>Поиск в каталоге<input aria-label=\"Поиск в каталоге\"></label></section>';} });";
        await File.WriteAllTextAsync(Path.Combine(directory, "main.js"), script.Replace("ELEMENT", element).Replace("CONTENT", name), token);
    }
}
static void Copy(string source, string destination)
{
    Directory.CreateDirectory(destination);
    foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
    foreach (var directory in Directory.GetDirectories(source)) Copy(directory, Path.Combine(destination, Path.GetFileName(directory)));
}
sealed class Projects(Guid[] known, string root) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => known.Contains(projectId) ? Task.FromResult(root) : throw new KeyNotFoundException();
    public Task DemandIdleAsync(Guid projectId, string path, CancellationToken token) => Task.CompletedTask;
}
sealed class Settings(Guid[] known) : IPluginProjectSettings
{
    private readonly ConcurrentDictionary<(Guid, string), bool> disabled = new();
    public ConcurrentQueue<object> Writes { get; } = new();
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token)
    {
        if (!known.Contains(projectId)) throw new KeyNotFoundException();
        return Task.FromResult<IReadOnlySet<string>>(disabled.Where(item => item.Key.Item1 == projectId && item.Value).Select(item => item.Key.Item2).ToHashSet(StringComparer.Ordinal));
    }
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token)
    { if (!known.Contains(projectId)) throw new KeyNotFoundException(); Writes.Enqueue(new { projectId, pluginId, enabled }); disabled[(projectId, pluginId)] = !enabled; return Task.CompletedTask; }
}
