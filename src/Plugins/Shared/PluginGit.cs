using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;

namespace TodoGraph.PluginSupport;

public sealed record GitResult(int Code, string Output, string Error);
public sealed record GitObservation(string Directory, string Common, string GitDirectory, string? Head, string? Branch, string Token, string IndexPath);
public static class PluginGit
{
    public static Task<GitResult> Run(string directory, string[] args, CancellationToken token, string? index = null) =>
        RunCore(directory, args, token, index, presenceOnly: false);
    public static async Task<bool> HasOutput(string directory, string[] args, CancellationToken token)
    {
        var result = await RunCore(directory, args, token, index: null, presenceOnly: true);
        if (result.Code != 0 || !string.IsNullOrWhiteSpace(result.Error))
            throw new InvalidOperationException("Полнота проверки Git не подтверждена: " + result.Error.Trim());
        return result.Output.Length > 0;
    }
    private static async Task<GitResult> RunCore(string directory, string[] args, CancellationToken token, string? index, bool presenceOnly)
    {
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "git.exe" : "git") { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, StandardOutputEncoding = new UTF8Encoding(false, true) };
        foreach (var value in new[] { "--no-pager", "--no-optional-locks", "--literal-pathspecs", "-c", "core.fsmonitor=false", "-c", "core.longpaths=true", "-c", "gc.auto=0", "-c", "maintenance.auto=false" }.Concat(args)) start.ArgumentList.Add(value);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0"; start.Environment["GCM_INTERACTIVE"] = "Never"; start.Environment["LC_ALL"] = "C";
        if (index is not null) start.Environment["GIT_INDEX_FILE"] = index;
        using var process = Process.Start(start) ?? throw new IOException("Git не запущен."); process.StandardInput.Close();
        try
        {
            var output = presenceOnly ? Presence(process.StandardOutput, token) : Limited(process.StandardOutput, token);
            var error = Limited(process.StandardError, token);
            var streams = Task.WhenAll(output, error); var exit = process.WaitForExitAsync(token);
            await Task.WhenAny(streams, exit); if (streams.IsFaulted) await streams;
            await Task.WhenAll(streams, exit); return new(process.ExitCode, await output, await error);
        }
        catch { if (!process.HasExited) { try { process.Kill(true); } catch (InvalidOperationException) { } } await process.WaitForExitAsync(CancellationToken.None); throw; }
    }
    private static async Task<string> Presence(StreamReader reader, CancellationToken token)
    {
        // Drain to EOF and require the exit code; an early kill cannot prove an empty result.
        // Retain only a presence marker, never an incomplete list of paths.
        var buffer = new char[4096]; var any = false;
        while (await reader.ReadAsync(buffer, token) > 0) any = true;
        return any ? "\0" : "";
    }
    private static async Task<string> Limited(StreamReader reader, CancellationToken token)
    {
        var result = new StringBuilder(); var buffer = new char[4096]; int size;
        while ((size = await reader.ReadAsync(buffer, token)) > 0) { if (result.Length + size > 4 * 1024 * 1024) throw new IOException("Git output превышает 4 МиБ; неполные данные не используются."); result.Append(buffer, 0, size); }
        return result.ToString();
    }
    public static async Task<string> Required(string directory, string[] args, CancellationToken token, string? index = null)
    {
        var result = await Run(directory, args, token, index);
        if (result.Code != 0) throw new InvalidOperationException("Git отклонил действие: " + result.Error.Trim()); return result.Output.TrimEnd('\r', '\n');
    }
    public static string Address(string path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) : throw new ArgumentException("Нужен абсолютный корень worktree.");
    public static bool Same(string a, string b) => Address(a).Equals(Address(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    public static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static async Task<GitObservation> Observe(IPluginProjectContext projects, IGitWorktreeSummaryReader reader, Guid projectId, string directory, CancellationToken token)
    {
        directory = Address(directory); var root = await projects.RepositoryAsync(projectId, token);
        var row = await reader.ReadWorktreeAsync(root, directory, token);
        if (!row.Exists || row.Prunable || row.Summary.State != "Ready") throw new InvalidOperationException("Полный Git-статус worktree недоступен.");
        if (!Same(await Required(directory, ["rev-parse", "--show-toplevel"], token), directory)) throw new InvalidOperationException("Нужен корень worktree, не вложенная папка.");
        var common = Address(await Required(directory, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token));
        var gitDirectory = Address(await Required(directory, ["rev-parse", "--absolute-git-dir"], token));
        var head = await Run(directory, ["rev-parse", "--verify", "HEAD"], token);
        var branch = await Run(directory, ["symbolic-ref", "--quiet", "HEAD"], token);
        var indexPath = Path.Combine(gitDirectory, "index");
        var fingerprint = File.Exists(indexPath) ? Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(indexPath, token))) : "absent";
        var headValue = head.Code == 0 ? head.Output.Trim() : null;
        var branchValue = branch.Code == 0 ? branch.Output.Trim() : null;
        if (row.Head != headValue || (row.Branch is null ? null : "refs/heads/" + row.Branch) != branchValue) throw new InvalidOperationException("HEAD изменился во время чтения. Обновите данные.");
        return new(directory, common, gitDirectory, headValue, branchValue, Digest(directory + "\0" + headValue + "\0" + branchValue + "\0" + fingerprint), indexPath);
    }
    public static FileStream Lease(string common)
    {
        DemandPlain(common);
        try { return new(Path.Combine(common, "todograph-plugin-mutation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException("В репозитории уже выполняется Git-действие. Дождитесь его исхода."); }
    }
    public static void DemandPlain(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Изменение через junction/symlink отключено.");
    }
    public static string DataDirectory(string common, string plugin) => Path.Combine(common, "todograph-plugin-receipts", plugin);
}

public sealed record PluginReceipt(Guid RequestId, string State, string? Message, object? Result = null);
public static partial class MutationJournal
{
    private sealed record Stored(Guid RequestId, string Payload, string State, string? Message, JsonElement? Result);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = JournalJson.Default };
    private static readonly JsonSerializerOptions LegacyPayloadJson = new(JsonSerializerDefaults.Web);
    [System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
    [System.Text.Json.Serialization.JsonSerializable(typeof(Stored))]
    private partial class JournalJson : System.Text.Json.Serialization.JsonSerializerContext;
    public static PluginReceipt? Read(string directory, Guid id)
    {
        var file = Path.Combine(directory, id.ToString("N") + ".json");
        if (!File.Exists(file)) return null;
        var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(file), Json) ?? throw new IOException("Повреждённая квитанция.");
        return new(stored.RequestId, stored.State == "Pending" ? "Unknown" : stored.State, stored.Message ?? (stored.State == "Pending" ? "Исход не подтверждён. Не повторяйте с новым RequestId." : null), stored.Result);
    }
    public static Task<PluginReceipt> Execute(string directory, Guid id, object payload, Func<CancellationToken, Task<object>> mutate, CancellationToken token) =>
        Execute(directory, id, payload, mutate, token, LegacyPayloadJson);
    public static async Task<PluginReceipt> Execute(string directory, Guid id, object payload, Func<CancellationToken, Task<object>> mutate, CancellationToken token, JsonSerializerOptions payloadJson)
    {
        if (id == Guid.Empty) throw new ArgumentException("RequestId обязателен.");
        PluginGit.DemandPlain(directory); Directory.CreateDirectory(directory); PluginGit.DemandPlain(directory);
        var file = Path.Combine(directory, id.ToString("N") + ".json"); var json = JsonSerializer.Serialize(payload, payload.GetType(), payloadJson);
        if (File.Exists(file))
        {
            var previous = JsonSerializer.Deserialize<Stored>(File.ReadAllText(file), Json)!;
            if (previous.Payload != json) throw new InvalidOperationException("RequestId уже использован с другими аргументами."); return Read(directory, id)!;
        }
        // Never repeat an action after interruption, even if the folder/address is reused later.
        await Write(new(id, json, "Pending", null, null), FileMode.CreateNew);
        try
        {
            var result = await mutate(token); var stored = new Stored(id, json, "Completed", null, JsonSerializer.SerializeToElement(result, result.GetType(), payloadJson));
            await Write(stored, FileMode.Create); return new(id, "Completed", null, result);
        }
        catch (Exception error)
        {
            var message = "Исход операции не подтверждён: " + error.Message + " Не повторяйте под новым RequestId; проверьте Git и исходную квитанцию.";
            await Write(new(id, json, "Unknown", message, null), FileMode.Create); return new(id, "Unknown", message);
        }
        async Task Write(Stored stored, FileMode mode)
        {
            // A truncated/crashed write fails closed on future reads; it never authorizes replay.
            await using var stream = new FileStream(file, mode, FileAccess.Write, FileShare.Read);
            await JsonSerializer.SerializeAsync(stream, stored, Json, CancellationToken.None); await stream.FlushAsync(CancellationToken.None); stream.Flush(true);
        }
    }
    public static IResult Result(PluginReceipt receipt) => Results.Json(receipt, statusCode: receipt.State == "Completed" ? 200 : 409);
    public static IResult Result(PluginReceipt receipt, JsonSerializerOptions options) => Results.Json(receipt, options, statusCode: receipt.State == "Completed" ? 200 : 409);
}
