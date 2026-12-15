using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace TodoGraph.Plugins.Host;

// Client-only AppHost mode. Does not initialize HTTP, DB, sessions or execute a source package.
public static class PluginMaintenanceClient
{
    public static async Task<int> RunAsync(string catalog, string[] args, CancellationToken token = default)
    {
        if (!OperatingSystem.IsWindows()) { Console.Error.WriteLine("Plugin maintenance CLI requires Windows."); return 2; }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancel.Cancel(); }; Console.CancelKeyPress += handler;
        PluginMaintenanceRequest? request = null; var accepted = false;
        try
        {
            if (args.Length % 2 != 0) throw new ArgumentException("Use explicit --action/--plugin-id/--operation-id/... value pairs.");
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var allowed = new HashSet<string>(["--action", "--plugin-id", "--operation-id", "--expected-version", "--previous-package", "--package", "--session-id", "--second-plugin-id", "--second-expected-version"], StringComparer.Ordinal);
            for (var index = 0; index < args.Length; index += 2)
                if (!allowed.Contains(args[index]) || !values.TryAdd(args[index], args[index + 1])) throw new ArgumentException("Unsupported or duplicate CLI argument: " + args[index]);
            var action = values.GetValueOrDefault("--action", "Info");
            var operation = Guid.TryParse(values.GetValueOrDefault("--operation-id"), out var parsed) ? parsed : Guid.Empty;
            var previous = values.GetValueOrDefault("--previous-package"); var next = values.GetValueOrDefault("--package");
            request = new(action, Path.GetFullPath(catalog).TrimEnd(Path.DirectorySeparatorChar), values.GetValueOrDefault("--plugin-id"), operation,
                values.GetValueOrDefault("--expected-version"), previous is null ? null : Path.GetFullPath(previous), next is null ? null : Path.GetFullPath(next),
                action == "Update" && previous is not null ? PluginPackageTree.Read(previous).Fingerprint : null,
                action == "Update" && next is not null ? PluginPackageTree.Read(next).Fingerprint : null, values.GetValueOrDefault("--session-id"),
                values.GetValueOrDefault("--second-plugin-id"), values.GetValueOrDefault("--second-expected-version"));
            if (action is "Update" or "Recover")
                Console.WriteLine($"Operation: {request.OperationId:D}; plugin: {request.PluginId}. Closing this client does not cancel an accepted host operation.");
            var reply = await SendAsync(request, cancel.Token); accepted = reply.State != "Rejected";
            Print(reply);
            if (action is "Info" or "Status" or "RestartStatus") return reply.State == "Rejected" ? 2 : 0;
            var last = JsonSerializer.Serialize(reply, PluginMaintenanceProtocol.Json);
            while (reply.State is "Queued" or "WaitingPlugin" or "WaitingDeployment" or "Preparing" or "Running" or "Recovering" or "RestartPreparing" or "RestartCancelling")
            {
                await Task.Delay(1000, cancel.Token);
                reply = await SendAsync(new(action.StartsWith("Restart", StringComparison.Ordinal) ? "RestartStatus" : "Status", request.Catalog, request.PluginId, request.OperationId), cancel.Token);
                var current = JsonSerializer.Serialize(reply, PluginMaintenanceProtocol.Json);
                if (current != last) { Print(reply); last = current; }
            }
            return reply.State is "Succeeded" or "Recovered" or "RestartPrepared" or "RestartCancelled" ? 0 : 1;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or OperationCanceledException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine(error is OperationCanceledException ? "Клиент остановлен/истекло ожидание подключения. Исход принятого запроса не подтверждён; автоматического повтора нет." : error.Message);
            if (request?.OperationId != Guid.Empty && request is not null)
                Console.Error.WriteLine($"Сверка тем же ID: npm.cmd run update:todo-graph-plugin -- -Action Status -PluginId {request.PluginId} -OperationId {request.OperationId:D} -SessionId {request.SessionId ?? "<session-id>"}");
            if (!accepted) Console.Error.WriteLine("Если pipe недоступен, проверьте обновление host, Recovery:VerificationWrapper и совпадение Windows user/elevation. Не используйте HTTP/shell fallback.");
            return 2;
        }
        finally { Console.CancelKeyPress -= handler; }
    }

    internal static async Task<PluginMaintenanceReply> SendAsync(PluginMaintenanceRequest request, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(15));
        await using var pipe = new NamedPipeClientStream(".", PluginMaintenanceProtocol.PipeName(request.Catalog), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(deadline.Token);
        await PluginMaintenanceProtocol.WriteAsync(pipe, request, deadline.Token);
        var reply = await PluginMaintenanceProtocol.ReadAsync<PluginMaintenanceReply>(pipe, deadline.Token);
        if (reply.Protocol != 1 || !string.Equals(reply.Catalog, request.Catalog, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Maintenance protocol/installation mismatch. No fallback or automatic repeat.");
        return reply;
    }
    private static void Print(PluginMaintenanceReply reply)
    {
        Console.WriteLine($"{reply.State}: {reply.Message}");
        if (reply.Queue is { } queue) Console.WriteLine($"Queue position: {queue.Position} of {queue.Total}. Owner: {queue.Owner}");
        if (reply.OperationId is { } operation) Console.WriteLine($"Operation {operation:D}; phase={reply.Phase ?? "not prepared"}; runtime={reply.RuntimeState ?? "not loaded"}; version={reply.RuntimeVersion ?? "unknown"}.");
        if (reply.JournalPath is { } journal) Console.WriteLine("Journal: " + journal);
    }
}
