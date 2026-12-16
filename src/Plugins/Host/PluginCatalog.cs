using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

public sealed partial class PluginCatalog : IDisposable, IPluginProjectScope
{
    private readonly List<Loaded> loaded = [];
    private readonly List<object> errors = [];
    private readonly Dictionary<string, string> installed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PluginManifest> manifests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PluginInstallation> installations = new(StringComparer.Ordinal);
    private IsolatedPluginRuntime? runtime;
    internal string PackageDirectory { get; private set; } = "";
    internal string UpdateStore => PluginUpdateStartupFence.StoreFor(PackageDirectory);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    private sealed record Loaded(PluginManifest Manifest, string Directory);
    public static PluginCatalog Discover(IServiceCollection services, string directory, ILogger logger)
    {
        var catalog = new PluginCatalog { PackageDirectory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) };
        var updateFences = PluginUpdateStartupFence.Read(catalog.PackageDirectory);
        foreach (var fence in updateFences)
            catalog.errors.Add(new { id = fence.Id, state = "Failed", code = "PluginUpdateRecoveryRequired", operationId = fence.OperationId, message = fence.Message });
        var retirementFences = PluginRetirementStartupFence.Read(catalog.PackageDirectory, logger);
        foreach (var id in retirementFences.Order(StringComparer.Ordinal))
            catalog.errors.Add(new { id, state = "Failed", code = "PluginRetirementUnresolved", message = PluginRetirementStartupFence.Message });
        services.AddScoped<IPluginProjectAvailability, PluginProjectAvailability>();
        services.AddScoped<IPluginPackageScripts, PluginPackageScripts>();
        services.AddScoped<IPluginPublicApi, PluginPublicApi>();
        services.AddConfiguredPluginImportSnapshots();
        services.AddSingleton<IPluginProjectScope>(catalog);
        services.AddSingleton<IsolatedPluginRuntime>();
        services.AddHostedService<IsolatedPluginLifetime>();
        if (!Directory.Exists(directory)) { catalog.RegisterLaunchProviders(services, []); services.AddSingleton(catalog); return catalog; }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var folder in Directory.EnumerateDirectories(directory).Order(StringComparer.Ordinal))
        {
            try
            {
                DemandPlain(folder);
                var file = Path.Combine(folder, "plugin.json");
                if (!File.Exists(file)) continue;
                if (new FileInfo(file).Length > 65536) throw new InvalidDataException("Манифест больше 64 КиБ.");
                var manifestJson = File.ReadAllText(file);
                PluginPublicApiDeclaration.ValidateManifest(manifestJson);
                var manifest = JsonSerializer.Deserialize<PluginManifest>(manifestJson, Json) ?? throw new InvalidDataException("Пустой манифест.");
                if (string.IsNullOrWhiteSpace(manifest.Id) || !Regex.IsMatch(manifest.Id, "^[a-z][a-z0-9-]{1,63}$") || manifest.ApiVersion != 1 || !Version.TryParse(manifest.Version, out _) || string.IsNullOrWhiteSpace(manifest.Name))
                    throw new InvalidDataException("Неподдерживаемый ID/ApiVersion/version/name плагина.");
                if (manifest.RuntimeMode is not ("startup" or "isolated-v1") || manifest.RuntimeMode == "isolated-v1" && string.IsNullOrWhiteSpace(manifest.Assembly))
                    throw new InvalidDataException("Неподдерживаемый runtimeMode: backend требует isolated-v1 с DLL; default startup допустим только без backend.");
                IsolatedExports.Validate(manifest);
                _ = ApplicationLaunchPresentationContracts.Snapshot(manifest);
                _ = ApplicationLaunchCommandContracts.Snapshot(manifest);
                if (!seen.Add(manifest.Id)) throw new InvalidDataException("Повторный ID плагина.");
                var installation = PluginInstallation.Read(folder);
                catalog.installed.Add(manifest.Id, folder);
                catalog.manifests.Add(manifest.Id, manifest);
                catalog.installations.Add(manifest.Id, installation);
                // Read journals before any package code can execute.
                if (updateFences.Any(fence => fence.Id == manifest.Id || fence.Id == Path.GetFileName(folder))) continue;
                if (PluginRetirementStartupFence.Matches(retirementFences, manifest.Id, folder)) continue;
                if (File.Exists(Path.Combine(folder, "disabled"))) { catalog.errors.Add(new { id = manifest.Id, state = "Disabled", message = "Отключён файлом disabled; данные сохранены." }); continue; }
                if (manifest.Assembly is not null && manifest.RuntimeMode != "isolated-v1")
                {
                    catalog.errors.Add(new { id = manifest.Id, state = "Failed", code = "PluginBackendLifecycleRequired",
                        message = "Backend startup/root-DI loader удалён. Подготовьте explicit isolated-v1 пакет с поддержанными imports/exports и проверенными HTTP/JSON/worker lifecycle. Данные и принадлежность сохранены; DLL не исполнялась. Новый пакет подключается только отдельным явным действием." });
                    continue;
                }
                var tabElements = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in manifest.Contributions ?? [])
                {
                    if (!Regex.IsMatch(item.Slot, "^[a-z][a-z0-9.-]{1,79}$") || !Regex.IsMatch(item.Element, "^[a-z][a-z0-9]*-[a-z0-9-]+$") || !item.Entry.EndsWith(".js", StringComparison.Ordinal)) throw new InvalidDataException("Некорректная UI contribution.");
                    if (!File.Exists(Child(folder, item.Entry))) throw new InvalidDataException("Отсутствует UI entry плагина.");
                    if (PluginUiSlots.RequiresTitle(item.Slot) && (string.IsNullOrWhiteSpace(item.Title) || item.Title.Length > 80 || item.Title != item.Title.Trim() || item.Title.Any(char.IsControl) || !tabElements.Add(item.Slot + ":" + item.Element)))
                        throw new InvalidDataException("Вкладке/панели нужны название до 80 символов и уникальный element в этой точке пакета.");
                }
                catalog.loaded.Add(new(manifest, folder));
            }
            catch (Exception error) { catalog.errors.Add(new { id = Path.GetFileName(folder), state = "Failed", message = error.Message }); logger.LogWarning(error, "Plugin {Folder} not loaded", folder); }
        }
        // Resolve dependencies without running plugin code first. Missing/cyclic dependants stay disabled.
        var ordered = new List<Loaded>(); var pending = catalog.loaded.ToList();
        while (pending.Count > 0)
        {
            var next = pending.FirstOrDefault(item => (item.Manifest.Dependencies ?? []).All(id => ordered.Any(other => other.Manifest.Id == id) &&
                (catalog.installations[id].ProjectId is null || catalog.installations[id].ProjectId == catalog.installations[item.Manifest.Id].ProjectId)));
            if (next is null) { foreach (var item in pending) catalog.errors.Add(new { id = item.Manifest.Id, state = "Failed", message = "Отсутствующая/циклическая зависимость или несовместимая проектная принадлежность." }); break; }
            ordered.Add(next); pending.Remove(next);
        }
        catalog.loaded.Clear(); catalog.loaded.AddRange(ordered);
        // Alias claims are catalog-wide, not first-wins or scoped by loading order. Refuse every
        // conflicting package before any DLL executes, then remove dependants of those packages.
        var aliasConflicts = catalog.loaded.SelectMany(item => (item.Manifest.Contributions ?? []).SelectMany(ui => (ui.Aliases ?? []).Select(alias => (Alias: alias, Id: item.Manifest.Id))))
            .GroupBy(item => item.Alias, StringComparer.Ordinal).Where(group => group.Count() > 1).ToArray();
        var conflictedIds = aliasConflicts.SelectMany(group => group.Select(item => item.Id)).ToHashSet(StringComparer.Ordinal);
        foreach (var id in conflictedIds.Order(StringComparer.Ordinal))
            catalog.errors.Add(new { id, state = "Failed", code = "PluginUiAliasConflict", message = "Conflicting worktree.tab aliases: " +
                string.Join(", ", aliasConflicts.Where(group => group.Any(item => item.Id == id)).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group => group.Key + " [" + string.Join(", ", group.Select(item => item.Id).Order(StringComparer.Ordinal)) + "]")) + ". No conflicting package was activated." });
        catalog.loaded.RemoveAll(item => conflictedIds.Contains(item.Manifest.Id));
        while (true)
        {
            var activeIds = catalog.loaded.Select(item => item.Manifest.Id).ToHashSet(StringComparer.Ordinal);
            var unavailable = catalog.loaded.Where(item => (item.Manifest.Dependencies ?? []).Any(id => !activeIds.Contains(id))).ToArray();
            if (unavailable.Length == 0) break;
            foreach (var item in unavailable)
            { catalog.loaded.Remove(item); catalog.errors.Add(new { id = item.Manifest.Id, state = "Failed", code = "PluginDependencyUnavailable", message = "A required dependency was refused because of a UI alias conflict." }); }
        }
        var providers = new List<(PluginManifest Manifest, ServiceDescriptor Descriptor)>();
        foreach (var plugin in catalog.loaded)
        {
            var before = services.ToHashSet();
            if (plugin.Manifest.Exports.Contains(IsolatedExports.AssignmentGuard, StringComparer.Ordinal))
            {
                var id = plugin.Manifest.Id;
                services.AddScoped<IPluginAssignmentGuard>(provider => new IsolatedAssignmentGuard(id, provider.GetRequiredService<IsolatedPluginRuntime>()));
            }
            if (plugin.Manifest.Exports.Contains(IsolatedExports.LaunchEngine, StringComparer.Ordinal))
            {
                if (services.Any(item => item.ServiceType == typeof(ModuleContracts.Applications.IApplicationLaunchEngine)))
                    throw new InvalidOperationException("Несколько application-launch-engine exports не поддержаны; выберите один установленный движок.");
                var id = plugin.Manifest.Id;
                services.AddSingleton<ModuleContracts.Applications.IApplicationLaunchEngine>(provider => new IsolatedLaunchEngine(id, provider.GetRequiredService<IsolatedPluginRuntime>()));
            }
            if (plugin.Manifest.Exports.Contains(IsolatedExports.DevelopmentChatFeature, StringComparer.Ordinal))
                services.AddSingleton<IDevelopmentChatFeature, IsolatedDevelopmentChatFeature>();
            if (plugin.Manifest.Exports.Contains(IsolatedExports.LaunchProvider, StringComparer.Ordinal))
            {
                var id = plugin.Manifest.Id;
                services.AddScoped<ModuleContracts.Applications.IApplicationLaunchProvider>(provider => new IsolatedLaunchProvider(id, provider.GetRequiredService<IsolatedPluginRuntime>()));
            }
            providers.AddRange(services.Where(item => item.ServiceType == typeof(ModuleContracts.Applications.IApplicationLaunchProvider) && !before.Contains(item))
                .Select(item => (plugin.Manifest, item)));
        }
        catalog.RegisterLaunchProviders(services, providers);
        services.AddSingleton(catalog); return catalog;
    }
    public void Map(WebApplication app)
    {
        runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
        PluginPublicApiEndpoints.Map(app);
        var group = app.MapGroup("/api/plugins");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext; http.Response.Headers.CacheControl = "no-store";
            if (http.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) || http.Request.Headers.TryGetValue("Origin", out var raw) &&
                (!Uri.TryCreate(raw, UriKind.Absolute, out var origin) || !origin.IsLoopback || !origin.Authority.Equals(http.Request.Host.Value, StringComparison.OrdinalIgnoreCase))) return Results.StatusCode(403);
            try { return await next(context); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
            catch (HttpRequestException) { return Results.Problem("Каталог моделей недоступен. Выбор сохранён в форме; восстановите OpenCode и повторите сохранение.", statusCode: 503); }
            catch (OperationCanceledException) when (!http.RequestAborted.IsCancellationRequested) { return Results.Problem("Каталог моделей не ответил. Повторите сохранение профиля.", statusCode: 503); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return Results.Problem("Операция плагина не подтверждена: " + error.Message, statusCode: 503); }
        });
        group.MapGet("", () => new { apiVersion = 1, plugins = loaded.Where(IsAvailable).Select(item => CurrentManifest(item)).Select(manifest => new { manifest.Id, manifest.Name, manifest.Icon, manifest.Version, manifest.ReleasedAt, manifest.RuntimeMode,
            ownerProjectId = installations[manifest.Id].ProjectId, ownerProjectName = installations[manifest.Id].ProjectName,
            contributions = PluginUiSlots.ProjectContributions(manifest) }),
            errors = errors.Concat(loaded.Where(item => item.Manifest.RuntimeMode == "isolated-v1" && !IsAvailable(item)).Select(item => (object)new { id = item.Manifest.Id, state = "Failed", message = runtime.Read(item.Manifest.Id)?.Message ?? "Isolated runtime ещё не готов." })) });
        group.MapPost("/{id}/enabled", (string id, EnablePlugin request) =>
        {
            if (!installed.TryGetValue(id, out var folder)) throw new KeyNotFoundException();
            var file = Path.Combine(folder, "disabled");
            if (request.Enabled) { if (File.Exists(file)) File.Delete(file); } else File.WriteAllText(file, "Disabled by explicit TodoGraph UI action. Restart required. Plugin data are preserved.");
            return Results.Ok(new { id, request.Enabled, restartRequired = true });
        });
        group.MapGet("/projects/{projectId:guid}", async (Guid projectId, IPluginProjectSettings settings, CancellationToken token) =>
            await ProjectCatalog(projectId, settings, token));
        group.MapPost("/projects/{projectId:guid}/{id}/enabled", async (Guid projectId, string id, EnablePlugin request, IPluginProjectSettings settings, CancellationToken token) =>
        {
            if (!manifests.ContainsKey(id)) throw new KeyNotFoundException();
            if (!Allows(id, projectId)) return Results.Json(new { error = "Плагин принадлежит другому проекту.", pluginId = id, projectId, code = "PluginNotAvailableForProject" }, statusCode: 403);
            if (!loaded.Any(item => item.Manifest.Id == id && IsAvailable(item))) throw new InvalidOperationException("Плагин не загружен глобально. Сначала включите его в общих настройках и штатно перезапустите TodoGraph.");
            await settings.SetEnabledAsync(projectId, id, request.Enabled, token);
            return Results.Ok(await ProjectCatalog(projectId, settings, token));
        });
        foreach (var item in loaded)
        {
            var current = item;
            group.MapGet("/" + item.Manifest.Id + "/assets/{**file}", (string file) =>
            {
                if (!IsAvailable(current)) return Results.NotFound();
                var path = Child(current.Directory, file);
                var extension = Path.GetExtension(path);
                if (extension is not (".js" or ".css" or ".wasm") || !File.Exists(path)) return Results.NotFound();
                return Results.File(path, extension == ".js" ? "text/javascript" : extension == ".css" ? "text/css" : "application/wasm");
            });
            var pluginGroup = group.MapGroup("/" + item.Manifest.Id);
            pluginGroup.AddEndpointFilter((context, next) => GuardProjectAsync(current.Manifest.Id, context, next));
            // Generic durable preferences, partitioned by the current installed plugin, never by a body-supplied owner.
            if (app.Services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IPluginAiProfiles)))
            {
                var profilePath = "/projects/{projectId:guid}/ai-profiles/{purpose}";
                pluginGroup.MapGet(profilePath, async Task<IResult> (Guid projectId, string purpose, string? directory, IPluginAiProfiles profiles, CancellationToken token) =>
                {
                    try { return Results.Ok(await profiles.ReadAsync(projectId, current.Manifest.Id, purpose, directory, token)); }
                    catch (UnauthorizedAccessException error) { return Results.Json(new { error = error.Message, code = "PluginDisabledForProject", pluginId = current.Manifest.Id, projectId }, statusCode: 403); }
                });
                pluginGroup.MapPut(profilePath, async Task<IResult> (Guid projectId, string purpose, string? directory, WriteAiProfile request, IPluginAiProfiles profiles, CancellationToken token) =>
                {
                    try { return Results.Ok(await profiles.WriteAsync(projectId, current.Manifest.Id, purpose, directory, request.Profile, request.ExpectedRevision, token)); }
                    catch (UnauthorizedAccessException error) { return Results.Json(new { error = error.Message, code = "PluginDisabledForProject", pluginId = current.Manifest.Id, projectId }, statusCode: 403); }
                });
            }
            if (item.Manifest.RuntimeMode == "isolated-v1")
                // A literal package ID otherwise outranks generic platform routes
                // such as /{id}/enabled, even when that private pipeline returns 404.
                group.Map("/" + item.Manifest.Id + "/{**isolatedPath}", (HttpContext http) => runtime.InvokeAsync(current.Manifest.Id, http)).WithOrder(100);
        }
    }
    internal async Task<ProjectPluginCatalog> ProjectCatalog(Guid projectId, IPluginProjectSettings settings, CancellationToken token)
    {
        var disabled = await settings.DisabledAsync(projectId, token);
        var effective = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in loaded.Where(IsAvailable))
            if (Allows(item.Manifest.Id, projectId) && !disabled.Contains(item.Manifest.Id) && (item.Manifest.Dependencies ?? []).All(effective.Contains)) effective.Add(item.Manifest.Id);
        var available = loaded.Where(IsAvailable).Select(item => item.Manifest.Id).ToHashSet(StringComparer.Ordinal);
        return new(projectId, manifests.Values.Where(manifest => Allows(manifest.Id, projectId)).Select(manifest =>
        {
            var configured = !disabled.Contains(manifest.Id);
            var active = effective.Contains(manifest.Id);
            var reason = !available.Contains(manifest.Id) ? "Плагин отключён глобально или не загружен. Проверьте общий каталог плагинов." :
                !configured ? "Плагин отключён для этого проекта." : !active ? "Не включена обязательная зависимость: " +
                string.Join(", ", (manifest.Dependencies ?? []).Where(id => !effective.Contains(id))) : null;
            var current = loaded.FirstOrDefault(item => item.Manifest.Id == manifest.Id);
            var projected = current is null ? manifest : CurrentManifest(current);
            return new ProjectPluginInfo(projected.Id, projected.Name, projected.Version, active, configured, available.Contains(manifest.Id), reason) { ReleasedAt = projected.ReleasedAt };
        }).ToArray());
    }
    public bool Allows(string pluginId, Guid projectId) => installations.TryGetValue(pluginId, out var installation) &&
        (installation.ProjectId is null || installation.ProjectId == projectId);
    private bool IsAvailable(Loaded item) => item.Manifest.Assembly is null || runtime?.Read(item.Manifest.Id)?.State == "Running";
    private PluginManifest CurrentManifest(Loaded item) => item.Manifest.RuntimeMode == "isolated-v1" ? runtime?.Manifest(item.Manifest.Id) ?? item.Manifest : item.Manifest;
    internal PluginManifest CurrentManifest(string id) => CurrentManifest(loaded.Single(item => item.Manifest.Id == id));
    internal IEnumerable<(PluginManifest Manifest, string Directory)> IsolatedPackages() => loaded.Where(item => item.Manifest.RuntimeMode == "isolated-v1").Select(item => (item.Manifest, item.Directory));
    internal static string PackageChild(string root, string value) => Child(root, value);

    internal async ValueTask<object?> GuardProjectAsync(string id, EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (installations[id].ProjectId is { } owner &&
            (!context.HttpContext.Request.RouteValues.TryGetValue("projectId", out var value) || !Guid.TryParse(value?.ToString(), out var requested) || requested != owner))
            return Results.Json(new { error = "Плагин доступен только в контексте проекта-владельца.", pluginId = id, code = "PluginNotAvailableForProject" }, statusCode: 403);
        if (context.HttpContext.Request.RouteValues.TryGetValue("projectId", out var raw))
        {
            if (!Guid.TryParse(raw?.ToString(), out var projectId)) return Results.BadRequest();
            var settings = context.HttpContext.RequestServices.GetRequiredService<IPluginProjectSettings>();
            var state = (await ProjectCatalog(projectId, settings, context.HttpContext.RequestAborted)).Plugins.Single(item => item.Id == id);
            if (!state.Enabled) return Results.Json(new { error = state.Reason, pluginId = id, projectId, code = "PluginDisabledForProject" }, statusCode: 403);
        }
        return await next(context);
    }

    internal PluginManifest ReadIsolatedReplacement(PluginManifest before, string directory)
    {
        if (File.Exists(Path.Combine(directory, "disabled")) || PluginInstallation.Read(directory) != installations[before.Id])
            throw new InvalidOperationException("Принадлежность/disabled изменились. Нельзя продолжить обслуживание по старому подтверждению.");
        var file = Child(directory, "plugin.json");
        if (new FileInfo(file).Length > 65536) throw new InvalidDataException("Манифест больше 64 КиБ.");
        var manifestJson = File.ReadAllText(file);
        PluginPublicApiDeclaration.ValidateManifest(manifestJson);
        var next = JsonSerializer.Deserialize<PluginManifest>(manifestJson, Json) ?? throw new InvalidDataException("Пустой manifest.");
        IsolatedExports.Validate(next);
        _ = ApplicationLaunchPresentationContracts.Snapshot(next);
        _ = ApplicationLaunchCommandContracts.Snapshot(next);
        if (next.Id != before.Id || next.ApiVersion != 1 || next.RuntimeMode != "isolated-v1" || next.Assembly != before.Assembly ||
            !Version.TryParse(next.Version, out var version) || version <= Version.Parse(before.Version) || string.IsNullOrWhiteSpace(next.Name) ||
            !(next.Dependencies ?? []).SequenceEqual(before.Dependencies ?? []) || !next.Exports.SequenceEqual(before.Exports) ||
            !ApplicationLaunchCommandContracts.Same(next.LaunchCommands, before.LaunchCommands) || !PluginUiSlots.SameContributions(next.Contributions, before.Contributions))
            throw new InvalidOperationException("Isolated maintenance требует более новую версию того же ID/ABI/assembly/зависимостей/UI contributions. Для изменения контракта используйте полную выкладку.");
        foreach (var ui in next.Contributions ?? []) if (!File.Exists(Child(directory, ui.Entry))) throw new InvalidDataException("Отсутствует UI entry.");
        return next;
    }

    internal void DemandNoRetirement(string id) =>
        PluginRetirementStartupFence.DemandClear(PackageDirectory, id, installed.GetValueOrDefault(id));

    internal void DemandIsolatedMaintenance(PluginManifest current, string directory, Guid? operationId = null)
    {
        PluginRetirementStartupFence.DemandClear(PackageDirectory, current.Id, directory);
        var fences = PluginUpdateStartupFence.Read(PackageDirectory).Where(fence => fence.Id == current.Id).ToArray();
        if (fences.Any(fence => !fence.Verified || operationId is null || fence.OperationId != operationId))
            throw new InvalidOperationException("Есть незавершённая или неподтверждённая транзакция этого плагина. Сначала сверьте исходный журнал; обход через другой reload запрещён.");
        if (File.Exists(Path.Combine(directory, "disabled")) || PluginInstallation.Read(directory) != installations[current.Id])
            throw new InvalidOperationException("Принадлежность/disabled изменились; обслуживание не начиналось.");
        var file = Child(directory, "plugin.json");
        if (new FileInfo(file).Length > 65536 || JsonSerializer.Serialize(JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(file), Json), Json) != JsonSerializer.Serialize(current, Json))
            throw new InvalidOperationException("Установленный manifest изменился; сначала сверьте исходную установку. Обслуживание не начиналось.");
    }

    internal void DemandTransactionTarget(PluginPackageTransaction transaction)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(transaction.CatalogDirectory, PackageDirectory, comparison) ||
            !string.Equals(transaction.StoreDirectory, UpdateStore, comparison) ||
            !installed.TryGetValue(transaction.Journal.Id, out var actual) || !string.Equals(actual, transaction.Installed, comparison))
            throw new InvalidOperationException("Транзакция не принадлежит этому host/catalog/store. Произвольный destination или журнал другого экземпляра не принимается.");
    }
    private static string Child(string root, string value)
    {
        if (string.IsNullOrWhiteSpace(value) || Path.IsPathRooted(value) || value.Contains('\\') || value.Split('/').Any(part => part is "" or "." or ".." || part.Contains(':'))) throw new ArgumentException("Некорректный путь пакета плагина.");
        var path = Path.GetFullPath(Path.Combine(root, value));
        if (!path.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new ArgumentException("Путь вне пакета.");
        DemandPlain(path); return path;
    }
    internal static void DemandPlain(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new IOException("Reparse-point в пути плагина запрещён.");
    }
    public void Dispose() { } // Metadata-only catalog. Private generations belong to IsolatedPluginLifetime.
}
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record EnablePlugin(bool Enabled);
public sealed record ProjectPluginCatalog(Guid ProjectId, IReadOnlyList<ProjectPluginInfo> Plugins);
public sealed record ProjectPluginInfo(string Id, string Name, string Version, bool Enabled, bool ConfiguredEnabled, bool Available, string? Reason)
{
    public DateTimeOffset? ReleasedAt { get; init; }
}
