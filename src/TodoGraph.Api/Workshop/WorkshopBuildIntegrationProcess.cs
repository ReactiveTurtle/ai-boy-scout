using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModuleContracts.Inbox;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

internal sealed record WorkshopIntegrationCommand(Guid RequestId, string Mode, string Journal, WorkshopSourcePlugin Plugin,
    InboxTextRequest? Answer, int ParentId, long ParentStartedTicks, string Nonce);
internal sealed record WorkshopIntegrationCommandResult(Guid RequestId, string Nonce, bool Confirmed, string? State, string? Error,
    IReadOnlyList<string>? Files = null);
internal sealed record WorkshopIntegrationPhase(string Nonce, string Phase);

/// <summary>Fixed host-owned child command. Takes the normal build queue, then requests fresh authority before every phase.</summary>
internal sealed class WorkshopBuildIntegrationProcess(string platform, string? fixtureAssembly = null, string? fixtureAdmissionRoot = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal async Task<WorkshopIntegrationCommandResult> RunAsync(Guid id, string mode, string journal, WorkshopSourcePlugin plugin,
        InboxTextRequest? answer, Func<CancellationToken, Task> demandCurrent, CancellationToken token)
    {
        if (!PluginGit.Same(platform, plugin.Repository)) throw new UnauthorizedAccessException("Команда не относится к настроенной основной копии TodoGraph.");
        if (mode is not ("apply" or "reconcile" or "repair")) throw new ArgumentException("Неизвестная операция интеграции.");
        var nonce = Guid.NewGuid().ToString("N");
        var work = Path.Combine(journal, "commands", id.ToString("N") + "-" + nonce);
        PluginGit.DemandPlain(work); Directory.CreateDirectory(work); PluginGit.DemandPlain(work);
        using var parent = Process.GetCurrentProcess();
        var input = new WorkshopIntegrationCommand(id, mode, journal, plugin, answer, Environment.ProcessId,
            parent.StartTime.ToUniversalTime().Ticks, nonce);
        var inputPath = Path.Combine(work, "input.json");
        await Write(inputPath, input, token);
        var start = new ProcessStartInfo { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, CreateNoWindow = true, WorkingDirectory = platform };
        if (fixtureAssembly is not null || fixtureAdmissionRoot is not null)
        {
            // Constructor-only owned-fixture seam, never a config/env/API switch.
            if (fixtureAssembly is null || fixtureAdmissionRoot is null) throw new InvalidOperationException("Нужны обе части owned-fixture admission.");
            WorkshopBuildIntegrationJournal.DemandVerificationLock(fixtureAdmissionRoot);
            PluginGit.DemandPlain(fixtureAssembly);
            start.FileName = "dotnet"; start.ArgumentList.Add(fixtureAssembly); start.ArgumentList.Add(inputPath);
        }
        else
        {
            start.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell/v1.0/powershell.exe");
            string Quote(string value) => "'" + value.Replace("'", "''") + "'";
            var runner = Path.Combine(platform, "tools/WorkshopBuildIntegrationRunner/WorkshopBuildIntegrationRunner.csproj");
            PluginGit.DemandPlain(runner);
            if (!File.Exists(runner)) throw new InvalidOperationException("Не установлен поддержанный host runner интеграции. Обновите исходники/host штатно; свободный shell не является fallback.");
            var command = "$ErrorActionPreference = 'Continue'; dotnet run --project " + Quote(runner) + " -- " + Quote(inputPath) + "; exit $LASTEXITCODE";
            foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(platform, "scripts/invoke-verify.ps1"),
                "-SessionId", "workshop-integration-" + id.ToString("N"), "-Command", command }) start.ArgumentList.Add(arg);
            start.Environment.Remove("BOY_SCOUT_VERIFY_SESSION");
        }
        var diagnostics = new StringBuilder();
        using var process = Process.Start(start) ?? throw new IOException("Не удалось запустить фиксированную host-команду интеграции.");
        async Task Drain(StreamReader reader)
        {
            var buffer = new char[2048]; int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
                lock (diagnostics) { diagnostics.Append(buffer, 0, count); if (diagnostics.Length > 16000) diagnostics.Remove(0, diagnostics.Length - 16000); }
        }
        async Task Authorize()
        {
            string? granted = null;
            try
            {
                while (!process.HasExited)
                {
                    var request = await ReadIfPresent<WorkshopIntegrationPhase>(Path.Combine(work, "authority.request.json"), token);
                    if (request is not null && request.Nonce == nonce && request.Phase != granted && Guid.TryParseExact(request.Phase, "N", out _))
                    {
                        await demandCurrent(token); // AFTER queue admission, before each source/metadata phase.
                        await Write(Path.Combine(work, "authority.permit.json"), request, token);
                        granted = request.Phase;
                    }
                    await Task.Delay(100, token);
                }
            }
            catch { Kill(process); throw; }
        }
        var stdout = Drain(process.StandardOutput); var stderr = Drain(process.StandardError);
        try { await Task.WhenAll(process.WaitForExitAsync(token), stdout, stderr, Authorize()); }
        catch
        {
            Kill(process);
            try { await Task.WhenAll(stdout, stderr); } catch (OperationCanceledException) { }
            throw;
        }
        await Write(Path.Combine(work, "diagnostics.json"), new { tailOnly = true, text = diagnostics.ToString(), exitCode = process.ExitCode }, CancellationToken.None);
        var result = await ReadIfPresent<WorkshopIntegrationCommandResult>(Path.Combine(work, "result.json"), token)
            ?? throw new IOException("Команда не оставила подтверждённого результата. Сверьте исходный план; автоматического повтора нет. " + work);
        if (result.RequestId != id || result.Nonce != nonce || process.ExitCode != 0 && result.Confirmed)
            throw new IOException("Результат команды не соответствует исходному intent/admission.");
        return result;
    }

    internal static async Task<int> ExecuteAsync(string inputPath, CancellationToken token)
    {
        PluginGit.DemandPlain(inputPath);
        var input = await ReadIfPresent<WorkshopIntegrationCommand>(inputPath, token) ?? throw new IOException("Нет исходного host envelope.");
        var work = Path.Combine(input.Journal, "commands", input.RequestId.ToString("N") + "-" + input.Nonce);
        if (input.RequestId == Guid.Empty || !Regex.IsMatch(input.Nonce, "^[0-9a-f]{32}$") || input.Mode is not ("apply" or "reconcile" or "repair") ||
            !PluginGit.Same(inputPath, Path.Combine(work, "input.json")) || !PluginGit.Same(Environment.CurrentDirectory, input.Plugin.Repository))
            throw new UnauthorizedAccessException("Неверный адрес или вид host-команды.");
        WorkshopBuildIntegrationJournal.DemandVerificationLock(input.Plugin.Repository);
        async Task Authority(CancellationToken ct)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(30));
            var request = new WorkshopIntegrationPhase(input.Nonce, Guid.NewGuid().ToString("N"));
            await Write(Path.Combine(work, "authority.request.json"), request, deadline.Token);
            while (true)
            {
                using var parent = Process.GetProcessById(input.ParentId);
                if (parent.StartTime.ToUniversalTime().Ticks != input.ParentStartedTicks || parent.HasExited)
                    throw new UnauthorizedAccessException("Исходный host завершён или PID переиспользован; продолжение не разрешено.");
                var permit = await ReadIfPresent<WorkshopIntegrationPhase>(Path.Combine(work, "authority.permit.json"), deadline.Token);
                if (permit == request) return;
                await Task.Delay(50, deadline.Token);
            }
        }
        WorkshopIntegrationCommandResult result;
        try
        {
            var journal = new WorkshopBuildIntegrationJournal(input.Journal);
            if (input.Mode == "reconcile")
            {
                var read = await journal.ReconcileAsync(input.RequestId, input.Plugin, Authority, token);
                result = new(input.RequestId, input.Nonce, true, read.State, null, read.Files);
            }
            else
            {
                var answer = input.Answer ?? throw new UnauthorizedAccessException("Нет адресного ответа AInbox.");
                var receipt = input.Mode == "apply"
                    ? await journal.ApplyAsync(input.RequestId, input.Plugin, answer, Authority, token)
                    : await journal.CompleteAfterReapprovalAsync(input.RequestId, input.Plugin, answer, Authority, token);
                result = new(input.RequestId, input.Nonce, true, receipt.State, null);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            result = new(input.RequestId, input.Nonce, false, null, error.Message);
        }
        await Write(Path.Combine(work, "result.json"), result, CancellationToken.None);
        return result.Confirmed ? 0 : 1;
    }

    private static void Kill(Process process) { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } }
    private static async Task<T?> ReadIfPresent<T>(string path, CancellationToken token)
    {
        PluginGit.DemandPlain(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 128 * 1024) throw new IOException("Envelope превышает допустимый размер.");
            return await JsonSerializer.DeserializeAsync<T>(stream, Json, token);
        }
        catch (FileNotFoundException) { return default; }
        catch (DirectoryNotFoundException) { return default; }
        catch (UnauthorizedAccessException) when (!File.Exists(path)) { return default; }
    }
    private static async Task Write<T>(string path, T value, CancellationToken token)
    {
        PluginGit.DemandPlain(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(value, Json), token);
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
