using System.Text.Json;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

// Host validates inert metadata before loading code and before each replacement.
internal static class ApplicationLaunchPresentationContracts
{
    internal static void ValidateJson(JsonElement root)
    {
        foreach (var property in root.EnumerateObject().Where(property => property.Name.Equals("launchPresentation", StringComparison.OrdinalIgnoreCase)))
        {
            if (property.Name != "launchPresentation" || property.Value.ValueKind != JsonValueKind.Array || property.Value.GetArrayLength() > 32)
                throw new InvalidDataException("launchPresentation должен быть массивом до32 записей.");
            foreach (var entry in property.Value.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || entry.EnumerateObject().Any(field => field.Name is not ("component" or "infrastructure")) ||
                    !entry.TryGetProperty("component", out var name) || name.ValueKind != JsonValueKind.String ||
                    entry.TryGetProperty("infrastructure", out var infrastructure) && infrastructure.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidDataException("Запись launchPresentation требует component и необязательный boolean infrastructure.");
            }
        }
    }

    internal static IReadOnlyList<ApplicationLaunchPresentationEntry> Snapshot(PluginManifest manifest)
    {
        if (manifest.LaunchPresentation is null) return [];
        if (manifest.LaunchPresentation.Count > 32 || manifest.LaunchCommands is null && !manifest.Exports.Contains("application-launch-provider", StringComparer.Ordinal))
            throw new InvalidDataException("launchPresentation доступен только объявленному launch-провайдеру, до32 компонентов.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ApplicationLaunchPresentationEntry>();
        foreach (var entry in manifest.LaunchPresentation)
        {
            if (entry?.Component is not { Length: > 0 and <= 64 } name || !char.IsAsciiLetter(name[0]) ||
                name.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-')) || !names.Add(name))
                throw new InvalidDataException("Компоненты launchPresentation должны иметь уникальные точные ASCII имена до64 символов.");
            result.Add(new(new string(name.AsSpan()), entry.Infrastructure));
        }
        return result.AsReadOnly();
    }
}
