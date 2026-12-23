using System.Text.Json;
using ModuleContracts.Sessions;
using Microsoft.Extensions.DependencyInjection;

namespace SessionManagement;

internal sealed partial class ExternalChatSessions
{
    public Task<ExternalChatContractInspection> InspectWorkTurnContractAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token)
    {
        lock (readSync)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            var read = ReadContractInspection(consumer, projectId, linkId, token);
            pendingReads.Add(read);
            return Track(read);
        }
    }

    private async Task<ExternalChatContractInspection> ReadContractInspection(string consumer, Guid projectId, Guid linkId, CancellationToken caller)
    {
        var started = DateTimeOffset.UtcNow;
        ExternalChatContractInspection Incomplete(string code) => new(projectId, linkId, started, DateTimeOffset.UtcNow,
            ExternalContractProfileInspection.Incomplete(code));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller, stopping.Token, lifetime.ApplicationStopping);
        deadline.CancelAfter(TimeSpan.FromSeconds(25)); var token = deadline.Token;
        try
        {
            using var lease = await reads.AcquireAsync(1, token);
            if (!lease.IsAcquired) return Incomplete("ReadQueueFull");
            await using var scope = scopes.CreateAsyncScope();
            var link = await FindLink(scope, consumer, projectId, linkId, token);
            await Context(scope).DemandAsync(consumer, projectId, link.Directory, token);
            // This is GLOBAL source schema metadata, not facts about this native session.
            // Do not require a recognized native identity schema just to diagnose that schema.
            var inspection = await backend.InspectWorkTurnContractAsync(token);
            var fresh = await FindLink(scope, consumer, projectId, linkId, token);
            if (fresh.SessionId != link.SessionId || !Same(fresh.Directory, link.Directory))
                throw new InvalidOperationException("Привязка изменилась во время чтения контракта; перечитайте исходную ссылку.");
            await Context(scope).DemandAsync(consumer, projectId, link.Directory, token);
            token.ThrowIfCancellationRequested();
            if (!BoundedInspection(inspection)) return Incomplete("InspectionBoundsUnknown");
            return new(projectId, linkId, started, DateTimeOffset.UtcNow, inspection);
        }
        catch (OperationCanceledException) { return Incomplete(caller.IsCancellationRequested ? "Cancelled" : "ReadDeadlineOrStopping"); }
        catch (HttpRequestException) { return Incomplete("NativeUnavailable"); }
        catch (IOException) { return Incomplete("NativeUnavailable"); }
        catch (JsonException) { return Incomplete("SchemaCoverageUnknown"); }
        catch (FormatException) { return Incomplete("SchemaCoverageUnknown"); }
        catch (NotSupportedException) { return Incomplete("InspectionNotSupported"); }
        catch (InvalidOperationException) { throw new InvalidOperationException("Scope или источник inspection не подтверждены. Восстановите доступ к исходной ссылке и повторите только чтение."); }
    }

    private static bool BoundedInspection(ExternalContractProfileInspection value) =>
        value is { Coverage: "Complete" or "Incomplete", Code.Length: > 0 and <= 128, ComparedChecks: >= 0 and <= 256, Mismatches.Count: <= 128 } &&
        value.ExpectedProfile == ExternalContractProfileInspection.ProfileId &&
        (value.SourceVersion is null || value.SourceVersion.Length <= 128) &&
        value.Mismatches.All(item => item is { Scope.Length: > 0 and <= 32, Path.Length: > 0 and <= 256, Code.Length: > 0 and <= 64 }) &&
        (value.Descriptions is null || (value.Descriptions.Inbox is null || value.Descriptions.Inbox.Length <= 4096) &&
            (value.Descriptions.Messages is null || value.Descriptions.Messages.Length <= 4096)) &&
        OpenCode.NativeContractNodeInspection.Valid(value.NodeDetails, value.Mismatches) &&
        // JSON escaping can expand annotation strings. Check the actual serialized bound,
        // not just character counts, before crossing the isolated bridge/HTTP boundary.
        JsonSerializer.SerializeToUtf8Bytes(value).Length <= 60 * 1024;
}
