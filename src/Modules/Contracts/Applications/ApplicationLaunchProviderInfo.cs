namespace ModuleContracts.Applications;

/// <summary>A loaded package's real launch capability, not every installed plugin. Enabled includes host validation and dependencies.</summary>
public sealed record ApplicationLaunchProviderInfo(string PluginId, string Name, string Version, bool Enabled, string? Reason)
{
    public bool SupportsIndependentComponents { get; init; }
    public IReadOnlyList<ApplicationComponentAction> ComponentActions { get; init; } = Array.Empty<ApplicationComponentAction>();
    public IReadOnlyList<ApplicationLaunchPresentationEntry> LaunchPresentation { get; init; } = Array.Empty<ApplicationLaunchPresentationEntry>();
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ApplicationLaunchCommands? Commands { get; init; }
}
