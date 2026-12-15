namespace ModuleContracts.Sessions;

/// <summary>One addressed read-only run in an already registered chat. The service
/// owns native protocol, mandatory permission/instruction/model checks and recovery.
/// Trusted consumer owns its project admission and durable submission intent.
/// MaySubmit must be false once that intent has been recorded: missing input then
/// requires reconciliation, never a replacement prompt/session. By default no tools.
/// Trusted consumers may supply bounded read-only host tools; no native tools/shell
/// are granted. The service owns caller attribution, exact permissions and transport.
/// Polling and tool callbacks may invoke guard concurrently: each consumer guard
/// must own its async unit of work; do not capture/reuse one scoped DbContext.</summary>
public interface IReadOnlyChatRuns
{
    /// <summary>Returns final answer text, excluding explicitly phased native commentary; legacy unphased text remains supported.</summary>
    Task<string> RunAsync(ReadOnlyChatRunRequest request, Func<Task> beforeSubmit, Func<Task> guard, CancellationToken token);
}
public sealed record ReadOnlyChatRunRequest(Guid ChatId, string Directory, string InstructionKey, string Instructions,
    string InputId, string Context, string Model, string? Variant, bool MaySubmit)
{
    public IReadOnlyList<ReadOnlyChatTool> Tools { get; init; } = [];
    /// <summary>Opt-in failure lifecycle, not a permission grant. After exact input
    /// ownership is observed or the sole prompt POST may have been admitted,
    /// SessionManagement awaits bounded native interruption (resume=false) before
    /// propagating failure/cancellation. Cleanup revalidates the registered chat
    /// and addressed context; unsafe/unavailable cleanup preserves the original
    /// error and is reported without native IDs. Never submits replacement input.</summary>
    public bool InterruptOnFailure { get; init; }
}
/// <summary>Trusted in-process callback, not an untrusted executable definition.
/// Consumer enforces project/file/revision boundaries and read-only semantics.
/// Schema and implementation must reject unknown fields. Results are untrusted DATA.</summary>
public sealed record ReadOnlyChatTool(string Name, string Description, System.Text.Json.Nodes.JsonObject InputSchema,
    Func<System.Text.Json.Nodes.JsonObject, CancellationToken, Task<string>> InvokeAsync);
public sealed class ReadOnlyChatGuardException(string message) : InvalidOperationException(message);
public sealed class ReadOnlyChatModelFailureException(string message) : InvalidOperationException(message);
public sealed class ReadOnlyChatToolsUnavailableException(string message) : InvalidOperationException(message);
