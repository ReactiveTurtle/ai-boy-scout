using System.Text.Json;
using System.Text.Json.Serialization;

namespace TodoGraph.Plugins.Host;

// Host-owned metadata, written only by explicit installation, never part of the author's manifest.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PluginInstallation([property: JsonRequired] Guid? ProjectId, string? ProjectName)
{
    public const string FileName = ".todograph-installation.json";
    public static PluginInstallation Read(string directory)
    {
        var file = Path.Combine(directory, FileName);
        if (!Directory.EnumerateFileSystemEntries(directory, FileName).Any()) return new(null, null); // Existing installed packages keep their global scope.
        if (!File.Exists(file) || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 || new FileInfo(file).Length > 8192)
            throw new InvalidDataException("Некорректная привязка установленного плагина.");
        var value = JsonSerializer.Deserialize<PluginInstallation>(File.ReadAllText(file), new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("Пустая привязка установленного плагина.");
        if (value.ProjectId == Guid.Empty || value.ProjectId is null && value.ProjectName is not null)
            throw new InvalidDataException("Некорректный проект установленного плагина.");
        return value;
    }
}
