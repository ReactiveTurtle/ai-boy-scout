namespace ModuleContracts.Plugins;

/// <summary>Подтверждённый host адрес одной операции. Не consent, не receipt и не native ownership.</summary>
public sealed record WorktreeMutationContext(Guid ProjectId, Guid RequestId, string Repository, string Directory);
