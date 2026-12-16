using System.Text.Json;

namespace ModuleContracts.Applications;

/// <summary>Host-only admission for a declared independent application command.
/// The public API dispatcher owns the returned short scope; plugins never import it.
/// It does not own processes, grant consent, deduplicate native operations or send Stop.</summary>
public interface IApplicationCommandAdmission
{
    Task<IDisposable> EnterAsync(Guid projectId, string pluginId, JsonElement input, CancellationToken token);
    /// <summary>Contract поступает только из текущего host manifest. Старая реализация
    /// не может молча пропустить обязательное durable требование до native callback.</summary>
    Task<IDisposable> EnterAsync(Guid projectId, string pluginId, JsonElement input, string? worktreeGuardContract, CancellationToken token)
    {
        if (worktreeGuardContract is not null)
            throw new InvalidOperationException("Host admission не поддерживает обязательную защиту worktree. Требуется совместимый host; callback не разрешён.");
        return EnterAsync(projectId, pluginId, input, token);
    }
}
