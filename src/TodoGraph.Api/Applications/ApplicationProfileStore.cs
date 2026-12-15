using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Api.Applications;

/// <summary>Project-owned launch scripts; the old machine-local profile is a read-only migration source.</summary>
public sealed class ApplicationProfileStore(string directory)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public ApplicationProfile Read(Project project)
    {
        var path = Path.Combine(project.FullPath, ".todograph", "launch", "profile.json");
        if (!File.Exists(path))
        {
            var legacy = Path.Combine(directory, $"{project.Id:N}.json");
            return File.Exists(legacy) ? Deserialize(legacy) : new ApplicationProfile([]);
        }
        var profile = Deserialize(path);
        Validate(profile);
        profile = profile with { Services = profile.Services.Select(service => service with
            { Command = File.ReadAllText(GetScriptPath(project, service)) }).ToArray(),
            Files = profile.Files?.Select(file => file with { Content = ApplicationLaunchFiles.ReadContent(ApplicationLaunchFiles.StoredPath(project, file)) }).ToArray() };
        Validate(profile);
        return profile with { Version = Fingerprint(profile) };
    }

    public ApplicationProfile Write(Project project, ApplicationProfile profile)
    {
        Validate(profile);
        if (!System.IO.Directory.Exists(project.FullPath)) throw new DirectoryNotFoundException("Папка проекта не найдена.");
        var revision = Guid.NewGuid().ToString("N");
        var root = Path.Combine(project.FullPath, ".todograph", "launch");
        var folder = Path.Combine(root, "versions", revision);
        ApplicationLaunchFiles.NoLinks(project.FullPath, Path.Combine(root, "profile.json"));
        ApplicationLaunchFiles.NoLinks(project.FullPath, folder);
        System.IO.Directory.CreateDirectory(folder);
        ApplicationLaunchFiles.NoLinks(project.FullPath, folder);
        var services = profile.Services.Select((service, index) =>
        {
            var relative = $".todograph/launch/versions/{revision}/service-{index + 1}.ps1";
            File.WriteAllText(Path.Combine(project.FullPath, relative), service.Command, new UTF8Encoding(true));
            return service with { ScriptPath = relative };
        }).ToArray();
        profile = profile with { Services = services, Files = ApplicationLaunchFiles.Publish(project, revision, profile.Files) };
        profile = profile with { Version = Fingerprint(profile) };
        var path = Path.Combine(root, "profile.json");
        var temporary = Path.Combine(root, revision + ".tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(profile, Json));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return profile;
    }

    public static void Validate(ApplicationProfile profile)
    {
        ApplicationLaunchFiles.Validate(profile.Files);
        if (profile.Services is null || profile.Services.Length > 16)
            throw new ArgumentException("В профиле может быть до 16 сервисов.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ports = new HashSet<int>();
        foreach (var service in profile.Services)
        {
            if (service is null || string.IsNullOrWhiteSpace(service.Name) || service.Name.Length > 120 || !names.Add(service.Name.Trim()))
                throw new ArgumentException("Укажите уникальное название каждого сервиса (до 120 символов).");
            if (string.IsNullOrWhiteSpace(service.Command) || service.Command.Length > 16000)
                throw new ArgumentException($"Укажите команду запуска сервиса «{service.Name}» (до 16000 символов).");
            if (string.IsNullOrWhiteSpace(service.Directory) || Path.IsPathRooted(service.Directory) ||
                service.Directory.Split(['/', '\\']).Contains(".."))
                throw new ArgumentException("Рабочая папка должна быть относительной внутри worktree; для корня укажите точку.");
            if (service.Ports is null || service.Ports.Length > 16 || service.Ports.Any(port => port is < 1 or > 65535 || !ports.Add(port)))
                throw new ArgumentException("TCP-порты должны быть уникальными во всём профиле, от 1 до 65535 (до 16 на сервис).");
        }
        ApplicationStartComposition.ValidateProfile(profile);
    }

    public static string GetScriptPath(Project project, ApplicationServiceProfile service)
    {
        if (string.IsNullOrWhiteSpace(service.ScriptPath) || Path.IsPathRooted(service.ScriptPath))
            throw new InvalidDataException("У сервиса не указан проектный скрипт запуска.");
        var root = Path.GetFullPath(Path.Combine(project.FullPath, ".todograph", "launch")) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(project.FullPath, service.ScriptPath));
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Скрипт запуска должен находиться в .todograph/launch проекта.");
        ApplicationLaunchFiles.NoLinks(project.FullPath, path);
        return path;
    }

    private static string ReadStateFile(string path)
    {
        // Polling readers must not prevent atomic manifest/state replacement on Windows.
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
    private static ApplicationProfile Deserialize(string path) => JsonSerializer.Deserialize<ApplicationProfile>(ReadStateFile(path), Json)
        ?? throw new InvalidDataException("Не удалось прочитать профиль приложения.");
    private static string Fingerprint(ApplicationProfile profile) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(profile with { Version = string.Empty }, Json)));
}
