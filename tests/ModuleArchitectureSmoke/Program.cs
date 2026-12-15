using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Xml.Linq;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");
var root = Path.GetFullPath(".");
using var manifest = JsonDocument.Parse(File.ReadAllText("src/Modules/modules.json"));
var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
void Add(string owner, JsonElement paths)
{
    foreach (var item in paths.EnumerateArray()) Check(owners.TryAdd(Path.GetFullPath(item.GetString()!), owner), "Project belongs to multiple modules: " + item);
}
Add("shared", manifest.RootElement.GetProperty("shared"));
Add("host", manifest.RootElement.GetProperty("hosts"));
foreach (var module in manifest.RootElement.GetProperty("modules").EnumerateObject()) Add(module.Name, module.Value);
var actualProjects = Directory.GetFiles("src", "*.csproj", SearchOption.AllDirectories).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
Check(actualProjects.SetEquals(owners.Keys), "Every source project must have an explicit module/shared/host owner in src/Modules/modules.json");
var assemblies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
foreach (var project in owners.Keys)
{
    var xml = XDocument.Load(project);
    var name = xml.Descendants("AssemblyName").SingleOrDefault()?.Value ?? Path.GetFileNameWithoutExtension(project);
    Check(assemblies.TryAdd(name, owners[project]), "Duplicate assembly identity: " + name);
}
var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
var errors = new List<string>();
var evidence = new List<object>();
foreach (var (project, owner) in owners)
{
    var xml = XDocument.Load(project);
    errors.AddRange(ProjectErrors(project, xml, owners));
    foreach (var reference in xml.Descendants().Where(item => item.Name.LocalName is "PackageReference" or "Reference"))
    {
        var name = (reference.Attribute("Include")?.Value ?? "").Split(',')[0];
        if (assemblies.TryGetValue(name, out var other) && !Allowed(owner, other)) errors.Add($"{owner}: forbidden direct reference {name}");
    }
    var assemblyName = xml.Descendants("AssemblyName").SingleOrDefault()?.Value ?? Path.GetFileNameWithoutExtension(project);
    var binary = Path.Combine(Path.GetDirectoryName(project)!, "bin", configuration, "net10.0", assemblyName + ".dll");
    Check(File.Exists(binary), "Build BoyScout.sln before architecture verification: " + binary);
    using var stream = File.OpenRead(binary);
    using var pe = new PEReader(stream);
    var reader = pe.GetMetadataReader();
    var references = reader.AssemblyReferences.Select(handle => reader.GetString(reader.GetAssemblyReference(handle).Name)).ToArray();
    errors.AddRange(AssemblyErrors(owner, assemblyName, references, assemblies));
    evidence.Add(new { owner, project = Path.GetRelativePath(root, project), assemblyName, references });
}
// Explicit negative guards for BOTH existing TodoGraph and the peer module, not only new folders.
Check(!Allowed("TodoGraph", "SessionManagement") && !Allowed("SessionManagement", "TodoGraph"), "Bidirectional module isolation is ineffective");
Check(!Allowed("Inbox", "TodoGraph") && !Allowed("Inbox", "SessionManagement") && !Allowed("TodoGraph", "Inbox") &&
    !Allowed("SessionManagement", "Inbox") && Allowed("Inbox", "shared") && Allowed("host", "Inbox"), "Inbox module isolation is ineffective");
Check(!Allowed("TodoGraph", "host") && !Allowed("SessionManagement", "host") && !Allowed("shared", "TodoGraph"), "Modules/contracts can depend on the composition host or implementation");
Check(!Allowed("TodoGraph", "GitWorkspaces") && !Allowed("GitWorkspaces", "TodoGraph") &&
    !Allowed("GitWorkspaces", "SessionManagement") && !Allowed("GitWorkspaces", "Inbox") && !Allowed("GitWorkspaces", "host") &&
    !Allowed("shared", "GitWorkspaces") && Allowed("GitWorkspaces", "shared") && Allowed("host", "GitWorkspaces"),
    "GitWorkspaces must be a peer module, not a TodoGraph helper or a dependency of shared contracts");
Check(Allowed("TodoGraph", "TodoGraph") && Allowed("TodoGraph", "shared") && Allowed("SessionManagement", "shared") &&
    Allowed("host", "TodoGraph") && Allowed("host", "SessionManagement"), "Legitimate intra-module/shared/composition references were rejected");
// The real project graph is checked even when a declared reference is unused by the compiler.
var todoProject = Path.GetFullPath("src/TodoGraph.Api/TodoGraph.Api.csproj");
var sessionProject = Path.GetFullPath("src/Modules/SessionManagement/SessionManagement.csproj");
var hostProject = Path.GetFullPath("src/AppHost/AppHost.csproj");
var gitProject = Path.GetFullPath("src/Modules/GitWorkspaces/GitWorkspaces.csproj");
XDocument Ref(string from, string to) => new(new XElement("Project", new XElement("ItemGroup", new XElement("ProjectReference", new XAttribute("Include", Path.GetRelativePath(Path.GetDirectoryName(from)!, to))))));
Check(ProjectErrors(todoProject, Ref(todoProject, sessionProject), owners).Count == 1, "Real ProjectReference validator accepted TodoGraph -> SessionManagement");
Check(ProjectErrors(sessionProject, Ref(sessionProject, todoProject), owners).Count == 1, "Real ProjectReference validator accepted SessionManagement -> TodoGraph");
Check(ProjectErrors(todoProject, Ref(todoProject, hostProject), owners).Count == 1, "Real ProjectReference validator accepted module -> host");
Check(ProjectErrors(hostProject, Ref(hostProject, sessionProject), owners).Count == 0, "Real ProjectReference validator rejected composition");
Check(ProjectErrors(todoProject, Ref(todoProject, gitProject), owners).Count == 1 &&
    ProjectErrors(gitProject, Ref(gitProject, todoProject), owners).Count == 1 &&
    ProjectErrors(gitProject, Ref(gitProject, hostProject), owners).Count == 1 &&
    ProjectErrors(hostProject, Ref(hostProject, gitProject), owners).Count == 0,
    "Real ProjectReference validator must isolate GitWorkspaces and allow host composition");
Check(AssemblyErrors("TodoGraph", "probe", ["GitWorkspaces"], assemblies).Count == 1 &&
    AssemblyErrors("GitWorkspaces", "probe", ["TodoGraph.Module", "SessionManagement"], assemblies).Count == 2 &&
    AssemblyErrors("host", "probe", ["GitWorkspaces"], assemblies).Count == 0,
    "Real AssemblyReference validator must isolate GitWorkspaces");
Check(AssemblyErrors("TodoGraph", "probe", ["SessionManagement"], assemblies).Count == 1 &&
    AssemblyErrors("SessionManagement", "probe", ["TodoGraph.Module"], assemblies).Count == 1 &&
    AssemblyErrors("host", "probe", ["SessionManagement", "TodoGraph.Module"], assemblies).Count == 0,
    "Real AssemblyReference validator does not enforce peer isolation/composition");
Check(errors.Count == 0, string.Join(Environment.NewLine, errors));
var output = Path.GetFullPath(Path.Combine("artifacts", "module-architecture", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(output);
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine("PASS: ALL source projects classified; TodoGraph, GitWorkspaces, SessionManagement, Inbox and BoyScout module boundaries checked via ProjectReference AND compiled AssemblyReference; only shared contracts/foundation and intra-module references allowed.");
Console.WriteLine("PASS: TodoGraph -> SessionManagement and reverse are forbidden; modules -> host and shared -> implementations are forbidden; AppHost composes peers outside both modules.");
Console.WriteLine("Evidence: " + output);

static bool Allowed(string from, string to) => from == "host" || to == "shared" || from == to;
static List<string> ProjectErrors(string project, XDocument xml, IReadOnlyDictionary<string, string> owners)
{
    var errors = new List<string>();
    foreach (var reference in xml.Descendants("ProjectReference"))
    {
        var target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, reference.Attribute("Include")!.Value.Replace('\\', Path.DirectorySeparatorChar)));
        if (!owners.TryGetValue(target, out var other) || !Allowed(owners[project], other)) errors.Add($"{owners[project]}: forbidden ProjectReference {project} -> {target}");
    }
    return errors;
}
static List<string> AssemblyErrors(string owner, string assembly, IEnumerable<string> references, IReadOnlyDictionary<string, string> owners) =>
    references.Where(name => owners.TryGetValue(name, out var other) && !Allowed(owner, other)).Select(name => $"{owner}: forbidden AssemblyReference {assembly} -> {name}").ToList();
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
