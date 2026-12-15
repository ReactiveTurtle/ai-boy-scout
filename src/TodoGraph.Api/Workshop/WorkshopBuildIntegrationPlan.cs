using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualStudio.SolutionPersistence.Serializer;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

// Host-only data, not an endpoint DTO, approval or a capability granted to the model.
internal sealed record WorkshopIntegrationFile(string Path, string BeforeRevision, byte[] After);
internal sealed record WorkshopBuildIntegrationPlan(string Root, string Key, string Plugin, Guid ProjectId,
    string SourceRevision, string Owner, string Project, IReadOnlyList<WorkshopIntegrationFile> Files, string Fingerprint);

/// <summary>Plans one bounded source-project enrollment. No MSBuild evaluation, source writes or plugin loading.</summary>
internal static class WorkshopBuildIntegrationPlanner
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static async Task<WorkshopBuildIntegrationPlan> PrepareAsync(string platform, WorkshopSourcePlugin plugin,
        string relative, string expectedRevision, string content, CancellationToken token)
    {
        platform = PluginGit.Address(platform);
        if (plugin.OwnerId != "todograph" || !PluginGit.Same(platform, plugin.Repository) ||
            !Regex.IsMatch(plugin.Id, "^[a-z][a-z0-9-]{1,63}$") ||
            !PluginGit.Same(plugin.Directory, Path.Combine(platform, "src/Plugins/Optional", plugin.Id)) ||
            plugin.Key != WorkshopPluginCatalog.Key(plugin.OwnerId, plugin.Repository, plugin.Directory))
            throw new UnauthorizedAccessException("Интеграция доступна только source-пакету TodoGraph в его штатном Optional-каталоге.");
        if (relative.Contains('/') || !Regex.IsMatch(relative, "^[A-Za-z][A-Za-z0-9_.-]*\\.csproj$"))
            throw new ArgumentException("Нужен один корневой C# project-файл пакета.");
        var projectPath = WorkshopFileTools.PathFor(plugin, relative);
        var bytes = Utf8.GetBytes(content);
        if (bytes.Length > 1024 * 1024) throw new ArgumentException("Project-файл превышает 1 МиБ.");
        var snapshot = await WorkshopPackageSnapshot.CaptureAsync(plugin, token);
        var previousProject = snapshot.Files.TryGetValue(relative, out var current) ? Digest(current) : "absent";
        if (previousProject != expectedRevision) throw new InvalidOperationException("Project-файл изменён; план не относится к его текущей версии.");
        foreach (var file in snapshot.Files.Keys)
        {
            if (file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && file != relative)
                throw new InvalidOperationException("Первый срез поддерживает один корневой project; другие проекты требуют отдельной интеграции.");
            if (new[] { ".props", ".targets", ".rsp" }.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase) ||
                Path.GetFileName(file).StartsWith("Directory.Build.", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Source-пакет содержит неподдержанный build input: " + file + ". Он не исполнен.");
        }
        if (!snapshot.Files.TryGetValue("plugin.json", out var manifestBytes)) throw new InvalidOperationException("Нет source plugin.json.");
        using var manifest = JsonDocument.Parse(manifestBytes);
        var assembly = manifest.RootElement.TryGetProperty("assembly", out var declaredAssembly) && declaredAssembly.ValueKind == JsonValueKind.String ? declaredAssembly.GetString() : null;
        if (manifest.RootElement.GetProperty("id").GetString() != plugin.Id || manifest.RootElement.GetProperty("apiVersion").GetInt32() != 1 || assembly is null ||
            !Regex.IsMatch(assembly, "^[A-Za-z][A-Za-z0-9_.-]*\\.dll$") || new[] { "ModuleContracts.dll", "PluginSupport.dll" }.Contains(assembly, StringComparer.OrdinalIgnoreCase) ||
            relative != Path.GetFileNameWithoutExtension(assembly) + ".csproj")
            throw new InvalidOperationException("Source manifest/assembly и имя project-файла должны точно совпадать.");
        ValidateProject(platform, plugin.Directory, assembly, content);

        var modulesPath = Path.Combine(platform, "src/Modules/modules.json");
        var solutionPath = Path.Combine(platform, "BoyScout.sln");
        var modulesBytes = await Read(modulesPath, token);
        var solutionBytes = await Read(solutionPath, token);
        var modules = JsonNode.Parse(modulesBytes)!.AsObject();
        var moduleMap = modules["modules"]!.AsObject();
        var classified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in new[] { modules["shared"]!.AsArray(), modules["hosts"]!.AsArray() }.Concat(moduleMap.Select(item => item.Value!.AsArray())))
            foreach (var path in group)
            {
                var absolute = Path.GetFullPath(Path.Combine(platform, path!.GetValue<string>().Replace('\\', Path.DirectorySeparatorChar)));
                if (!classified.Add(absolute)) throw new InvalidOperationException("Реестр уже содержит повторную принадлежность проекта; он не перезаписан.");
            }
        if (classified.Contains(projectPath)) throw new InvalidOperationException("Проект уже классифицирован. Новая интеграция не должна менять его владельца.");
        var owner = "WorkshopPlugin:" + plugin.Id;
        if (moduleMap.ContainsKey(owner)) throw new InvalidOperationException("Такой module owner уже существует; чужая запись не заменена.");
        var project = Path.GetRelativePath(platform, projectPath).Replace('\\', '/');
        moduleMap.Add(owner, new JsonArray(JsonValue.Create(project)));
        using var input = new MemoryStream(solutionBytes, writable: false);
        var solution = await SolutionSerializers.SlnFileV12.OpenAsync(input, token);
        if (solution.FindProject(project) is not null) throw new InvalidOperationException("Проект уже есть в solution без согласованного owner; сначала нужна адресная сверка.");
        solution.AddProject(project, folder: solution.AddFolder("/src/Plugins/"));
        using var output = new MemoryStream();
        await SolutionSerializers.SlnFileV12.SaveAsync(output, solution, token);
        var files = new WorkshopIntegrationFile[]
        {
            new("src/Modules/modules.json", Digest(modulesBytes), Utf8.GetBytes(modules.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n")),
            new("BoyScout.sln", Digest(solutionBytes), output.ToArray()),
            new(project, previousProject, bytes)
        };
        // A concurrent edit while preparing the proposal invalidates it, not its author's work.
        if (Digest(await Read(modulesPath, token)) != files[0].BeforeRevision || Digest(await Read(solutionPath, token)) != files[1].BeforeRevision ||
            (await WorkshopPackageSnapshot.CaptureAsync(plugin, token)).Revision != snapshot.Revision)
            throw new InvalidOperationException("Исходники/реестр изменились во время подготовки. Старый план не выдан как актуальный.");
        var fingerprint = Fingerprint(platform, plugin.ProjectId, plugin.Key, snapshot.Revision, owner, files);
        return new(platform, plugin.Key, plugin.Id, plugin.ProjectId, snapshot.Revision, owner, project, files, fingerprint);
    }

    internal static string Fingerprint(string root, Guid projectId, string key, string sourceRevision, string owner, IReadOnlyList<WorkshopIntegrationFile> files) =>
        PluginGit.Digest(root + "\n" + projectId.ToString("N") + "\n" + key + "\n" + sourceRevision + "\n" + owner + "\n" +
            string.Join("\n", files.Select(file => file.Path + "\0" + file.BeforeRevision + "\0" + Digest(file.After))));

    internal static void ValidateProject(string platform, string directory, string assembly, string content)
    {
        using var reader = XmlReader.Create(new StringReader(content), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var xml = XDocument.Load(reader);
        var root = xml.Root ?? throw new InvalidOperationException("Пустой project-файл.");
        if (root.Name != "Project" || root.Attributes().Count() != 1 || (string?)root.Attribute("Sdk") != "Microsoft.NET.Sdk")
            throw new InvalidOperationException("Интеграция поддерживает только стандартный Microsoft.NET.Sdk без дополнительных SDK/imports.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in root.Elements())
        {
            if (group.Name != "PropertyGroup" && group.Name != "ItemGroup" || group.HasAttributes)
                throw new InvalidOperationException("Неподдержанный build declaration: " + group.Name);
            foreach (var item in group.Elements())
            {
                if (item.HasElements) throw new InvalidOperationException("Вложенные project metadata не поддерживаются.");
                if (group.Name == "PropertyGroup")
                {
                    if (item.HasAttributes || !seen.Add(item.Name.ToString())) throw new InvalidOperationException("Повторное или условное project property.");
                    var valid = item.Name.ToString() switch
                    {
                        "TargetFramework" => item.Value == "net10.0",
                        "ImplicitUsings" or "Nullable" => item.Value == "enable",
                        "AssemblyName" => item.Value + ".dll" == assembly,
                        "RootNamespace" => Regex.IsMatch(item.Value, "^[A-Za-z_][A-Za-z0-9_]*(\\.[A-Za-z_][A-Za-z0-9_]*)*$"),
                        "OutputType" => item.Value == "Library",
                        _ => false
                    };
                    if (!valid) throw new InvalidOperationException("Неподдержанное project property: " + item.Name);
                }
                else
                {
                    if (item.Attributes().Count() != 1 || item.Attribute("Include") is not { } include)
                        throw new InvalidOperationException("Неподдержанные project inputs/metadata.");
                    if (item.Name == "FrameworkReference" && include.Value == "Microsoft.AspNetCore.App") continue;
                    if (item.Name != "ProjectReference" || Path.IsPathRooted(include.Value) || include.Value.IndexOfAny(['$', '@', '%', ';', '\r', '\n']) >= 0)
                        throw new InvalidOperationException("Project hooks, dependency installs и arbitrary references запрещены.");
                    var path = Path.GetFullPath(Path.Combine(directory, include.Value.Replace('\\', Path.DirectorySeparatorChar)));
                    if (!PluginGit.Same(path, Path.Combine(platform, "src/Modules/Contracts/ModuleContracts.csproj")) &&
                        !PluginGit.Same(path, Path.Combine(platform, "src/Plugins/Shared/PluginSupport.csproj")))
                        throw new InvalidOperationException("Допустимы только точные host shared contracts/foundation, не implementation или совпадающее имя файла.");
                }
            }
        }
        if (!seen.Contains("TargetFramework") || !seen.Contains("AssemblyName"))
            throw new InvalidOperationException("Явно укажите net10.0 и AssemblyName source manifest.");
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static async Task<byte[]> Read(string path, CancellationToken token)
    {
        PluginGit.DemandPlain(path);
        if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new IOException("Build inventory превышает 4 МиБ; он не обрезан.");
        var bytes = await File.ReadAllBytesAsync(path, token);
        if (bytes.Length > 4 * 1024 * 1024) throw new IOException("Build inventory вырос во время чтения.");
        return bytes;
    }
}
