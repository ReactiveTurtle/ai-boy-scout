using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.RegularExpressions;
using McMaster.NETCore.Plugins;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

/// <summary>Trusted host composition only. Not a plugin SDK, manifest capability or permission.
/// Registers an exact external package/assembly identity already loaded in the default context.</summary>
public static class PluginSharedLibraries
{
    private sealed record Registration(Type Anchor, string PackageId, string PackageVersion);
    private sealed record Metadata(string Name, Version Version, string Culture, string Token, string? PackageVersion, AssemblyName[] References);
    private sealed record PackageAssembly(string Path, Metadata Value);
    private const int MetadataBytes = 2097152;

    public static IServiceCollection AddPluginSharedLibrary(this IServiceCollection services, Type anchor, string packageId, string packageVersion)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(packageId);
        var assembly = anchor.Assembly;
        if (AssemblyLoadContext.GetLoadContext(assembly) != AssemblyLoadContext.Default || assembly.IsCollectible || assembly.IsDynamic ||
            anchor.HasElementType || anchor.IsGenericType || anchor.IsNested || !anchor.IsPublic ||
            assembly == typeof(ITodoGraphPlugin).Assembly || assembly == typeof(PluginSharedLibraries).Assembly ||
            assembly.GetReferencedAssemblies().Any(name => name.Name == typeof(ITodoGraphPlugin).Assembly.GetName().Name || name.Name == typeof(PluginSharedLibraries).Assembly.GetName().Name))
            throw Failure("Only simple public anchors from trusted external default/noncollectible libraries are eligible; private/plugin/SDK anchors are forbidden.");
        if (!Regex.IsMatch(packageId, "^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant)) throw Failure("Invalid host package identity.");
        if (NormalizeVersion(packageVersion) != packageVersion || PackageVersion(anchor) != packageVersion) throw Failure("Host package version does not match its actual assembly informational metadata.");
        var name = assembly.GetName().Name;
        if (services.Any(item => item.ServiceType == typeof(Registration) && item.ImplementationInstance is Registration existing &&
            (string.Equals(existing.Anchor.Assembly.GetName().Name, name, StringComparison.OrdinalIgnoreCase) || existing.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase))))
            throw Failure("Duplicate/conflicting host shared-library registration: " + packageId + ".");
        services.AddSingleton(new Registration(anchor, packageId, packageVersion));
        return services;
    }

    /// <summary>Reads the actual default assembly's package patch/prerelease from informational metadata,
    /// removing only optional build/commit metadata. AssemblyVersion is not a package version.</summary>
    public static string PackageVersion(Type anchor)
    {
        var assembly = anchor.Assembly;
        if (AssemblyLoadContext.GetLoadContext(assembly) != AssemblyLoadContext.Default || assembly.IsCollectible || assembly.IsDynamic)
            throw Failure("Package version anchors must belong to the noncollectible default context.");
        return NormalizeVersion(assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
    }

    internal sealed record Plan(Type[] SharedTypes, AssemblyName[] PrivateAssemblies)
    {
        internal void Configure(PluginConfig options)
        {
            options.DefaultContext = AssemblyLoadContext.Default;
            // McMaster 2.0 sharedTypes recursively shares references; private names have precedence.
            // Keep all unrelated package assemblies private even when a common anchor refers to one.
            foreach (var name in PrivateAssemblies) options.PrivateAssemblies.Add(name);
        }
    }

    internal static Plan Prepare(IServiceScopeFactory scopes, string mainAssembly, string packageDirectory, Type[] originalSharedTypes)
    {
        Registration[] registrations;
        using (var scope = scopes.CreateScope()) registrations = scope.ServiceProvider.GetServices<Registration>().ToArray();
        if (registrations.Length == 0) return new(originalSharedTypes, []); // No EF dependency or policy needed for the bounded plain host.
        if (registrations.Length > 32) throw Failure("At most 32 explicit shared libraries are supported.");
        var policy = registrations.ToDictionary(item => item.Anchor.Assembly.GetName().Name!, StringComparer.OrdinalIgnoreCase);
        var original = originalSharedTypes.Select(type => type.Assembly.GetName().Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = ManagedFiles(packageDirectory);
        var metadata = files.Select(path => (Path: path, Value: ReadMetadataChecked(path))).Where(item => item.Value is not null).Select(item => new PackageAssembly(item.Path, item.Value!)).ToArray();
        var requested = metadata.SelectMany(item => item.Value!.References.Select(reference => reference.Name!))
            .Concat(metadata.Select(item => item.Value!.Name)).Where(policy.ContainsKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var depsPath = Path.ChangeExtension(mainAssembly, ".deps.json");
        JsonDocument? deps = null;
        try
        {
            if (File.Exists(depsPath))
            {
                PluginCatalog.DemandPlain(depsPath);
                if (new FileInfo(depsPath).Length > MetadataBytes) throw Failure("Package .deps.json exceeds 2 MiB.");
                deps = JsonDocument.Parse(File.ReadAllBytes(depsPath), new JsonDocumentOptions { MaxDepth = 32 });
                Unique(deps.RootElement);
                // An explicit package declaration is a request even if all its references are optimized away.
                if (deps.RootElement.TryGetProperty("libraries", out var libraries) && libraries.ValueKind == JsonValueKind.Object)
                    foreach (var library in libraries.EnumerateObject())
                        foreach (var registration in registrations)
                            if (Split(library.Name).Id.Equals(registration.PackageId, StringComparison.OrdinalIgnoreCase)) requested.Add(registration.Anchor.Assembly.GetName().Name!);
            }
            foreach (var name in requested)
            {
                var registration = policy[name]; var host = registration.Anchor.Assembly.GetName();
                if (Path.GetFullPath(mainAssembly).Equals(Path.GetFullPath(registration.Anchor.Assembly.Location), StringComparison.OrdinalIgnoreCase) ||
                    metadata.Any(item => item.Path == mainAssembly && item.Value!.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    throw Failure("A plugin entry assembly cannot replace a registered common library: " + name + ".");
                if (deps is null) throw Failure("Missing .deps.json for shared-library request " + registration.PackageId + ".");
                ValidateRequest(deps.RootElement, registration);
                var copies = metadata.Where(item => item.Value!.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (copies.Length > 1) throw Failure("Ambiguous package assembly copies for " + name + ".");
                foreach (var copy in copies)
                    if (NormalizeVersion(copy.Value!.PackageVersion) != registration.PackageVersion || !SameIdentity(copy.Value, host))
                        throw Failure("Package DLL identity/informational version differs from approved host library " + registration.PackageId + "/" + registration.PackageVersion + ".");
                foreach (var reference in metadata.SelectMany(item => item.Value!.References).Where(reference => reference.Name!.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    if (reference.Version != host.Version || Token(reference) != Token(host) || (reference.CultureName ?? "") != (host.CultureName ?? ""))
                        throw Failure("Compiled assembly reference differs from approved host identity " + name + ".");
            }
            var shared = registrations.Where(item => requested.Contains(item.Anchor.Assembly.GetName().Name!)).Select(item => item.Anchor).ToArray();
            var protectedPrivate = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (shared.Length > 0)
            {
                // Match McMaster's actual recursive expansion, not just files which happened to be
                // bundled. A missing private name can otherwise unify with an available Default copy.
                var baseline = DefaultClosure(originalSharedTypes.Select(type => type.Assembly));
                var promoted = DefaultClosure(shared.Select(type => type.Assembly));
                var framework = FrameworkNames(promoted.Values);
                foreach (var item in promoted.Where(item => !baseline.ContainsKey(item.Key) && !requested.Contains(item.Key) && !framework.Contains(item.Key)))
                {
                    if (deps is null) throw Failure("Dependency metadata is required to admit private companion " + item.Key + ".");
                    DemandPrivateCompanion(item.Key, deps.RootElement, metadata, mainAssembly, requested);
                    protectedPrivate.Add(item.Key);
                }
                original.UnionWith(baseline.Keys);
                original.UnionWith(framework);
            }
            var privateNames = metadata.Select(item => item.Value.Name).Concat(protectedPrivate).Where(name => !requested.Contains(name) && !original.Contains(name))
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(name => new AssemblyName(name)).ToArray();
            return new(originalSharedTypes.Concat(shared).ToArray(), privateNames);
        }
        catch (JsonException) { throw Failure("Malformed package dependency metadata; no plugin code was executed."); }
        catch (BadImageFormatException) { throw Failure("Malformed managed PE metadata; no plugin code was executed."); }
        catch (InvalidOperationException error) when (!error.Message.StartsWith("PluginSharedLibraryCompatibility:", StringComparison.Ordinal))
        { throw Failure("Malformed package metadata: " + error.Message); }
        finally { deps?.Dispose(); }
    }

    // These are the same trusted Default roots the existing McMaster sharedTypes path expands.
    // No package assemblies/types are loaded, no scan of every root-loaded assembly is performed.
    private static Dictionary<string, Assembly> DefaultClosure(IEnumerable<Assembly> roots)
    {
        var result = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<Assembly>(roots);
        while (pending.TryDequeue(out var assembly))
        {
            if (AssemblyLoadContext.GetLoadContext(assembly) != AssemblyLoadContext.Default || assembly.IsCollectible || assembly.IsDynamic)
                throw Failure("Shared-library expansion contains a non-Default/private assembly.");
            if (!result.TryAdd(assembly.GetName().Name!, assembly)) continue;
            if (result.Count > 2048) throw Failure("Default shared-reference expansion exceeds 2048 assemblies.");
            foreach (var reference in assembly.GetReferencedAssemblies().OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                if (result.ContainsKey(reference.Name!)) continue;
                try { pending.Enqueue(AssemblyLoadContext.Default.LoadFromAssemblyName(reference)); }
                catch (Exception error) when (error is FileNotFoundException or FileLoadException or BadImageFormatException)
                { throw Failure("The trusted host common-library reference cannot be resolved: " + reference.FullName + ". Update the host's own library set explicitly."); }
            }
        }
        return result;
    }

    // Name prefixes and TPA membership alone do not establish framework ownership: TPA also
    // includes application/third-party DLLs. Recognize only runtime assets in the manifests
    // beside the actual fixed SDK/framework anchors, at their actual Default file locations.
    private static HashSet<string> FrameworkNames(IEnumerable<Assembly> candidates)
    {
        var files = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var root in new[] { (Anchor: typeof(object).Assembly, Manifest: "Microsoft.NETCore.App.deps.json"),
            (Anchor: typeof(IEndpointRouteBuilder).Assembly, Manifest: "Microsoft.AspNetCore.App.deps.json") })
        {
            var directory = Path.GetDirectoryName(root.Anchor.Location);
            if (string.IsNullOrEmpty(directory)) continue;
            var path = Path.Combine(directory, root.Manifest);
            if (!File.Exists(path)) continue; // No guessed framework directory/probing fallback.
            if (new FileInfo(path).Length > MetadataBytes) throw Failure("Host framework metadata exceeds the supported 2 MiB bound.");
            using var document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 32 });
            Unique(document.RootElement);
            if (!document.RootElement.TryGetProperty("targets", out var targets) || targets.ValueKind != JsonValueKind.Object) throw Failure("Malformed host framework asset manifest.");
            foreach (var target in targets.EnumerateObject())
            foreach (var library in target.Value.EnumerateObject())
            {
                if (!library.Value.TryGetProperty("runtime", out var runtime) || runtime.ValueKind != JsonValueKind.Object) continue;
                foreach (var asset in runtime.EnumerateObject())
                {
                    var filename = asset.Name.Split('/').Last();
                    if (filename.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && filename.IndexOfAny(['\\', ':']) < 0)
                        files.Add(Path.GetFullPath(Path.Combine(directory, filename)));
                }
            }
        }
        return candidates.Where(assembly => !string.IsNullOrEmpty(assembly.Location) && files.Contains(Path.GetFullPath(assembly.Location)))
            .Select(assembly => assembly.GetName().Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static void DemandPrivateCompanion(string name, JsonElement deps, PackageAssembly[] metadata, string mainAssembly, IReadOnlySet<string> shared)
    {
        // Deliberately bounded to a provable existing McMaster app-local resolution: one flat
        // DLL next to the entry, with matching managed runtime/package metadata and references.
        // A PrivateAssemblies hint is not enough when CLR can fall back to Default on a miss.
        var copies = metadata.Where(item => item.Value.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        var expected = Path.Combine(Path.GetDirectoryName(mainAssembly)!, name + ".dll");
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (copies.Length != 1 || !Path.GetFullPath(copies[0].Path).Equals(Path.GetFullPath(expected), comparison))
            throw Failure("Unapproved promoted companion " + name + " has no unique package-local private DLL beside the entry. Missing/non-flat private asset resolution is unsupported; bundle the exact helper in the package, do not rely on Default or external probing.");
        if (!deps.TryGetProperty("runtimeTarget", out var runtimeTarget) || !runtimeTarget.TryGetProperty("name", out var targetName) || targetName.ValueKind != JsonValueKind.String ||
            !deps.TryGetProperty("targets", out var targets) || !targets.TryGetProperty(targetName.GetString()!, out var target) || target.ValueKind != JsonValueKind.Object ||
            !deps.TryGetProperty("libraries", out var libraries) || libraries.ValueKind != JsonValueKind.Object)
            throw Failure("Missing private companion dependency metadata for " + name + ".");
        var filename = name + ".dll";
        var assets = target.EnumerateObject().SelectMany(library =>
            library.Value.TryGetProperty("runtime", out var runtime) && runtime.ValueKind == JsonValueKind.Object
                ? runtime.EnumerateObject().Where(asset => asset.Name.Split('/').Last().Equals(filename, StringComparison.OrdinalIgnoreCase)).Select(asset => (Library: library.Name, Asset: asset))
                : Enumerable.Empty<(string Library, JsonProperty Asset)>()).ToArray();
        if (assets.Length != 1 || !libraries.TryGetProperty(assets[0].Library, out var libraryInfo) || !libraryInfo.TryGetProperty("type", out var kind) || kind.GetString() is not ("package" or "project") ||
            NormalizeVersion(Split(assets[0].Library).Version) != NormalizeVersion(copies[0].Value.PackageVersion))
            throw Failure("Missing/ambiguous/exact-version private runtime asset for promoted companion " + name + ".");
        var declaration = assets[0].Asset;
        if (declaration.Name.Split('/').Any(part => part is "" or "." or ".." || part.IndexOfAny(['\\', ':']) >= 0) || declaration.Value.ValueKind != JsonValueKind.Object)
            throw Failure("Unsafe private companion runtime asset path for " + name + ".");
        if (declaration.Value.TryGetProperty("localPath", out var local))
        {
            if (local.ValueKind != JsonValueKind.String || !string.Equals(local.GetString(), filename, comparison))
                throw Failure("Only the exact flat package-local private companion asset is supported: " + name + ".");
        }
        else if (!string.Equals(declaration.Name, filename, comparison))
            throw Failure("Private companion with a non-flat asset key needs an exact flat localPath; external/non-flat private resolution is unsupported for " + name + ".");
        var copy = copies[0].Value;
        if (declaration.Value.TryGetProperty("assemblyVersion", out var version) &&
            (version.ValueKind != JsonValueKind.String || !Version.TryParse(version.GetString(), out var declared) || declared != copy.Version))
            throw Failure("Private companion runtime assembly version mismatch for " + name + ".");
        foreach (var item in metadata.Where(item => !shared.Contains(item.Value.Name)))
        foreach (var reference in item.Value.References.Where(reference => reference.Name!.Equals(name, StringComparison.OrdinalIgnoreCase)))
            if (reference.Version is not { } requestedVersion || requestedVersion.Major != copy.Version.Major || requestedVersion.Minor != copy.Version.Minor ||
                requestedVersion > copy.Version || Token(reference) != copy.Token || (reference.CultureName ?? "") != copy.Culture)
                throw Failure("Private companion compiled reference identity mismatch for " + name + ": " + item.Value.Name + " requests " + reference.FullName +
                    "; package asset is Version=" + copy.Version + ", Culture=" + copy.Culture + ", PublicKeyToken=" + copy.Token + ".");
    }

    private static void ValidateRequest(JsonElement deps, Registration registration)
    {
        if (!deps.TryGetProperty("libraries", out var libraries) || libraries.ValueKind != JsonValueKind.Object ||
            !deps.TryGetProperty("runtimeTarget", out var runtime) || !runtime.TryGetProperty("name", out var targetName) || targetName.ValueKind != JsonValueKind.String ||
            !deps.TryGetProperty("targets", out var targets) || targets.ValueKind != JsonValueKind.Object || !targets.TryGetProperty(targetName.GetString()!, out var target) || target.ValueKind != JsonValueKind.Object)
            throw Failure("Missing/ambiguous active target or libraries in dependency metadata for " + registration.PackageId + ".");
        var candidates = libraries.EnumerateObject().Where(item => Split(item.Name).Id.Equals(registration.PackageId, StringComparison.OrdinalIgnoreCase)).ToArray();
        var active = target.EnumerateObject().Where(item => Split(item.Name).Id.Equals(registration.PackageId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (candidates.Length != 1 || active.Length != 1 || candidates[0].Name != active[0].Name ||
            Split(candidates[0].Name).Version != registration.PackageVersion || !candidates[0].Value.TryGetProperty("type", out var type) || type.GetString() != "package")
            throw Failure("Exact package request is missing, ambiguous or mismatched: expected " + registration.PackageId + "/" + registration.PackageVersion + ".");
        var name = registration.Anchor.Assembly.GetName().Name + ".dll";
        if (!active[0].Value.TryGetProperty("runtime", out var assets) || assets.ValueKind != JsonValueKind.Object ||
            assets.EnumerateObject().Count(asset => asset.Name.Split('/').Last().Equals(name, StringComparison.OrdinalIgnoreCase)) != 1)
            throw Failure("Dependency metadata must map exactly one managed runtime asset for " + name + ".");
        var selectedAsset = assets.EnumerateObject().Single(item => item.Name.Split('/').Last().Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
        if (selectedAsset.ValueKind != JsonValueKind.Object || selectedAsset.TryGetProperty("assemblyVersion", out var declaredVersion) &&
            (declaredVersion.ValueKind != JsonValueKind.String || !Version.TryParse(declaredVersion.GetString(), out var assemblyVersion) || assemblyVersion != registration.Anchor.Assembly.GetName().Version))
            throw Failure("Managed runtime asset identity differs from approved host assembly " + name + ".");
        foreach (var other in target.EnumerateObject().Where(item => !item.Name.Equals(active[0].Name, StringComparison.Ordinal)))
            if (other.Value.TryGetProperty("runtime", out var others) && others.ValueKind == JsonValueKind.Object &&
                others.EnumerateObject().Any(asset => asset.Name.Split('/').Last().Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw Failure("Another package claims the registered assembly " + name + ".");
    }

    private static IEnumerable<string> ManagedFiles(string directory)
    {
        var pending = new Stack<string>(); pending.Push(directory); var result = new List<string>(); int entries = 0; long bytes = 0;
        while (pending.TryPop(out var current))
            foreach (var path in Directory.EnumerateFileSystemEntries(current))
            {
                if (++entries > 4096) throw Failure("Package inventory exceeds 4096 entries.");
                PluginCatalog.DemandPlain(path);
                if (Directory.Exists(path)) pending.Push(path);
                else
                {
                    bytes = checked(bytes + new FileInfo(path).Length); if (bytes > 268435456) throw Failure("Package exceeds 256 MiB.");
                    if (Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase)) result.Add(path);
                }
            }
        return result;
    }

    private static Metadata? ReadMetadata(string path)
    {
        using var stream = File.OpenRead(path); using var pe = new PEReader(stream);
        if (!pe.HasMetadata) return null; var reader = pe.GetMetadataReader(); if (!reader.IsAssembly) return null;
        var definition = reader.GetAssemblyDefinition();
        string? version = null;
        foreach (var handle in definition.GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
            var member = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (member.Parent.Kind != HandleKind.TypeReference) continue;
            var type = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
            if (reader.GetString(type.Namespace) != "System.Reflection" || reader.GetString(type.Name) != nameof(AssemblyInformationalVersionAttribute)) continue;
            if (version is not null) throw Failure("Duplicate informational version in managed library.");
            var blob = reader.GetBlobReader(attribute.Value); if (blob.ReadUInt16() != 1) throw Failure("Malformed informational version attribute.");
            version = blob.ReadSerializedString();
        }
        var references = reader.AssemblyReferences.Select(handle =>
        {
            var reference = reader.GetAssemblyReference(handle);
            var name = new AssemblyName { Name = reader.GetString(reference.Name), Version = reference.Version, CultureName = reader.GetString(reference.Culture) };
            var key = reader.GetBlobBytes(reference.PublicKeyOrToken);
            if ((reference.Flags & AssemblyFlags.PublicKey) != 0) name.SetPublicKey(key); else name.SetPublicKeyToken(key);
            return name;
        }).ToArray();
        var identity = new AssemblyName { Name = reader.GetString(definition.Name), Version = definition.Version, CultureName = reader.GetString(definition.Culture) };
        identity.SetPublicKey(reader.GetBlobBytes(definition.PublicKey));
        return new(identity.Name!, identity.Version!, identity.CultureName ?? "", Token(identity), version, references);
    }
    private static Metadata? ReadMetadataChecked(string path)
    {
        try { return ReadMetadata(path); }
        catch (BadImageFormatException) { throw Failure("Malformed managed PE metadata: " + Path.GetFileName(path) + "; no plugin code was executed."); }
    }
    private static bool SameIdentity(Metadata value, AssemblyName host) => value.Version == host.Version && value.Culture == (host.CultureName ?? "") && value.Token == Token(host);
    private static string Token(AssemblyName name) => Convert.ToHexString(name.GetPublicKeyToken() ?? []);
    private static (string Id, string Version) Split(string key)
    { var slash = key.LastIndexOf('/'); return slash <= 0 || slash == key.Length - 1 ? (key, "") : (key[..slash], key[(slash + 1)..]); }
    private static string NormalizeVersion(string? value)
    {
        var version = value?.Split('+')[0];
        if (version is null || version.Length > 128 || !Regex.IsMatch(version, "^(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)(-[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant)) throw Failure("Exact package SemVer (including patch) is required; AssemblyVersion alone is insufficient.");
        return version;
    }
    private static void Unique(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        { var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); foreach (var property in node.EnumerateObject()) { if (!names.Add(property.Name)) throw Failure("Duplicate/ambiguous dependency metadata key: " + property.Name + "."); Unique(property.Value); } }
        else if (node.ValueKind == JsonValueKind.Array) foreach (var item in node.EnumerateArray()) Unique(item);
    }
    private static InvalidOperationException Failure(string message) => new("PluginSharedLibraryCompatibility: " + message + " Rebuild the package against the host-approved exact libraries, or explicitly update the host policy through the standard updater; no implicit unification, package activation or private/root-DI fallback is granted.");
}
