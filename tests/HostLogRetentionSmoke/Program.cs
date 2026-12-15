using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TodoGraph.AppHost;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");
var root = Path.GetFullPath(Path.Combine("artifacts", "log-maintenance", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
Check(HostFileLogging.FileLimitBytes * HostFileLogging.RetainedFiles + 2 * 50L * 1024 * 1024 == 500L * 1024 * 1024,
    "Combined host/launcher budget changed");
var rolling = Path.Combine(root, "rolling");
Directory.CreateDirectory(rolling);
File.WriteAllText(Path.Combine(rolling, "api.log"), "historical data must not be deleted implicitly");
File.WriteAllText(Path.Combine(rolling, "state.db"), "not a log");
File.WriteAllText(Path.Combine(rolling, "host-20000101.log"), "old owned log");
using (var logs = new HostFileLogging(rolling, 1024, 3))
{
    for (var i = 0; i < 200; i++) logs.Logger.Information("Rolling {Index} {Padding}", i, new string('x', 240));
    logs.Logger.Warning("latest rolling marker");
}
var files = Directory.GetFiles(rolling, "host-*.log");
Check(files.Length <= 3, "Count retention did not include current file");
Check(!File.Exists(Path.Combine(rolling, "host-20000101.log")), "Age retention did not remove the old managed file");
Check(string.Concat(files.Select(File.ReadAllText)).Contains("latest rolling marker"), "Latest event lost");
Check(File.ReadAllText(Path.Combine(rolling, "api.log")) == "historical data must not be deleted implicitly", "Legacy log was implicitly deleted");
Check(File.ReadAllText(Path.Combine(rolling, "state.db")) == "not a log", "Unrelated data changed");
using (var logs = new HostFileLogging(rolling, 1024, 3)) logs.Logger.Error("restart marker");
Check(Directory.GetFiles(rolling, "host-*.log").Length <= 3, "Restart bypassed retention");
var ageOnly = Path.Combine(root, "age"); Directory.CreateDirectory(ageOnly);
File.WriteAllText(Path.Combine(ageOnly, "host-20000101.log"), "old owned log below count limit");
using (var logs = new HostFileLogging(ageOnly)) logs.Logger.Information("age-only marker");
Check(!File.Exists(Path.Combine(ageOnly, "host-20000101.log")), "Age retention only worked because count was exceeded");

var capture = Path.Combine(root, "capture");
using (var logs = new HostFileLogging(capture))
{
    Console.WriteLine("stdout русский marker");
    Console.Error.WriteLine("stderr marker");
    Console.Write(new string('z', 40_000));
    var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Logging:LogLevel:Default"] = "Information",
        ["Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command"] = "Warning"
    }).Build();
    using var factory = LoggerFactory.Create(b => { b.AddConfiguration(configuration.GetSection("Logging")); logs.Configure(b); });
    var sql = factory.CreateLogger("Microsoft.EntityFrameworkCore.Database.Command");
    sql.LogInformation("SQL success must not appear");
    sql.LogError("SQL error must remain");
    logs.Logger.Fatal(new IOException("startup failure marker"), "Startup failure");
}
var captured = string.Concat(Directory.GetFiles(capture, "host-*.log").Select(File.ReadAllText));
Check(captured.Contains("stdout русский marker") && captured.Contains("stderr marker"), "Console capture lost output");
Check(captured.Contains("SQL error must remain") && !captured.Contains("SQL success must not appear"), "SQL filter hides errors or keeps routine SQL");
Check(captured.Contains("startup failure marker"), "Startup failure lost");

var blocked = Path.Combine(root, "blocked");
File.WriteAllText(blocked, "file, not directory");
var refused = false;
try { using var bad = new HostFileLogging(blocked); } catch (IOException) { refused = true; }
Check(refused, "Invalid directory was silently accepted");
if (OperatingSystem.IsWindows())
{
    var lockedLogs = Path.Combine(root, "locked-retention"); Directory.CreateDirectory(lockedLogs);
    var old = Path.Combine(lockedLogs, "host-20000101.log"); File.WriteAllText(old, "locked history");
    using var locked = new FileStream(old, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    refused = false;
    try { using var bad = new HostFileLogging(lockedLogs); } catch (IOException) { refused = true; }
    Check(refused && File.Exists(old), "Failed retention did not refuse startup/preserve locked history");
    var runtimeLogs = Path.Combine(root, "runtime-retention-failure");
    using var runtime = new HostFileLogging(runtimeLogs, 1024, 3);
    for (var i = 0; i < 5; i++) runtime.Logger.Information("before lock {Index} {Padding}", i, new string('a', 240));
    var oldest = Directory.GetFiles(runtimeLogs, "host-*.log").Order(StringComparer.Ordinal).First();
    using var reader = new FileStream(oldest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    for (var i = 0; i < 500; i++) runtime.Logger.Information("after lock {Index} {Padding}", i, new string('b', 240));
    Check(Directory.GetFiles(runtimeLogs, "host-*.log").Length <= 4, "Failed runtime retention kept growing new files");
}

// Actual host/HTTP scenario: isolated DB, plugin directory, content root and logs;
// no native sessions, messages, credentials, production DB or application restart.
var instance = Path.Combine(root, "http"); Directory.CreateDirectory(instance);
File.WriteAllText(Path.Combine(instance, "appsettings.json"), """{"Logging":{"LogLevel":{"Default":"Information","Microsoft.AspNetCore":"Warning","Microsoft.EntityFrameworkCore.Database.Command":"Warning"}}}""");
using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
var configurationName = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
var dll = Path.GetFullPath(Path.Combine("src", "AppHost", "bin", configurationName, "net10.0", "TodoGraph.Api.dll"));
var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
foreach (var value in new[] { dll, "--contentRoot", instance, "--urls", "http://127.0.0.1:" + port }) start.ArgumentList.Add(value);
start.Environment["TODO_GRAPH_DB"] = Path.Combine(instance, "test.db");
start.Environment["TODOGRAPH_PLUGINS"] = Path.Combine(instance, "plugins");
start.Environment["TODOGRAPH_LOG_DIRECTORY"] = Path.Combine(instance, "logs");
start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
using var host = Process.Start(start)!;
var stdout = host.StandardOutput.ReadToEndAsync(); var stderr = host.StandardError.ReadToEndAsync();
try
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
    var deadline = DateTime.UtcNow.AddSeconds(60); var ready = false;
    while (DateTime.UtcNow < deadline && !host.HasExited)
    {
        try { ready = (await http.GetAsync($"http://127.0.0.1:{port}/api/health")).IsSuccessStatusCode; }
        catch (HttpRequestException) { } catch (TaskCanceledException) { }
        if (ready) break;
        await Task.Delay(150);
    }
    Check(ready, "Isolated HTTP host not ready");
    Check(Directory.GetFiles(Path.Combine(instance, "logs"), "host-*.log").Any(p => new FileInfo(p).Length > 0), "Actual host did not write managed logs");
    Check(!File.Exists(Path.Combine(instance, "logs", "api.log")), "Actual host recreated unbounded api.log");
}
finally
{
    if (!host.HasExited) host.Kill(entireProcessTree: true);
    await host.WaitForExitAsync();
    var nativeOutput = await stdout + await stderr;
    if (nativeOutput.Length > 0) File.WriteAllText(Path.Combine(instance, "native-capture.txt"), nativeOutput);
}
start.Environment["TODOGRAPH_LOG_DIRECTORY"] = Path.Combine(instance, "failure-logs");
start.ArgumentList.Clear();
foreach (var value in new[] { dll, "--contentRoot", Path.Combine(instance, "missing-root") }) start.ArgumentList.Add(value);
using (var failing = Process.Start(start)!)
{
    var errorOutput = failing.StandardError.ReadToEndAsync();
    var normalOutput = failing.StandardOutput.ReadToEndAsync();
    await failing.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
    Check(failing.ExitCode != 0, "Invalid host startup unexpectedly succeeded");
    Check(string.Concat(Directory.GetFiles(Path.Combine(instance, "failure-logs"), "host-*.log").Select(File.ReadAllText)).Contains("TodoGraph host startup/runtime failed"), "Actual early startup failure not captured");
    await Task.WhenAll(errorOutput, normalOutput);
}
Console.WriteLine("PASS: host rolling/count/age/restart/UTF8/Console/SQL/startup-error/HTTP checks. " + root);
static void Check(bool success, string message) { if (!success) throw new InvalidOperationException(message); }
