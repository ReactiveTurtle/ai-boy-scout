using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Plugins;
using TodoGraph.Api.OpenCode;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.Projects;

public sealed class ProjectAiProfiles(TodoGraphDbContext db, IPluginProjectAvailability availability,
    IOpenCodeSessionClient models) : IProjectAiDefaults, IPluginAiProfiles
{
    public async Task<ProjectAiDefaults> ReadAsync(Guid projectId, CancellationToken token)
    {
        await DemandProject(projectId, token);
        var row = await db.ProjectAiDefaults.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId, token);
        return new(Pair(row?.Model, row?.Variant), row?.Revision ?? 0);
    }

    public async Task<ProjectAiDefaults> WriteDefaultsAsync(Guid projectId, WriteAiProfile request, CancellationToken token)
    {
        await DemandProject(projectId, token);
        await Validate(request.Profile, request.ExpectedRevision, token);
        // CAS upsert is atomic even for concurrent first saves. Null rows retain revisions after reset.
        var count = request.ExpectedRevision == 0 ? await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO project_ai_defaults (ProjectId, Model, Variant, Revision)
            VALUES ({projectId}, {(request.Profile == null ? null : request.Profile.Model)}, {(request.Profile == null ? null : request.Profile.Variant)}, 1)
            ON CONFLICT (ProjectId) DO NOTHING
            """, token)
            : await db.ProjectAiDefaults.Where(item => item.ProjectId == projectId && item.Revision == request.ExpectedRevision)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Model, request.Profile == null ? null : request.Profile.Model)
                    .SetProperty(item => item.Variant, request.Profile == null ? null : request.Profile.Variant)
                    .SetProperty(item => item.Revision, item => item.Revision + 1), token);
        if (count != 1) throw Conflict();
        return await ReadAsync(projectId, token);
    }

    public async Task<PluginAiProfile> ReadAsync(Guid projectId, string pluginId, string purpose, string? directory, CancellationToken token)
    {
        await DemandAccess(projectId, pluginId, purpose, token);
        return await ReadCase(projectId, pluginId, purpose, Address(directory), token);
    }

    public async Task<PluginAiProfile> WriteAsync(Guid projectId, string pluginId, string purpose, string? directory,
        AiProfile? profile, long expectedRevision, CancellationToken token)
    {
        await DemandAccess(projectId, pluginId, purpose, token);
        var address = Address(directory);
        await Validate(profile, expectedRevision, token);
        // Recheck changing plugin prerequisites after the catalog request, before writing.
        await DemandAccess(projectId, pluginId, purpose, token);
        var count = expectedRevision == 0
            ? await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO plugin_ai_profiles (ProjectId, PluginId, Purpose, Directory, Model, Variant, Revision)
                VALUES ({projectId}, {pluginId}, {purpose}, {address}, {(profile == null ? null : profile.Model)}, {(profile == null ? null : profile.Variant)}, 1)
                ON CONFLICT (ProjectId, PluginId, Purpose, Directory) DO NOTHING
                """, token)
            : await db.PluginAiProfiles.Where(item => item.ProjectId == projectId && item.PluginId == pluginId && item.Purpose == purpose && item.Directory == address && item.Revision == expectedRevision)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Model, profile == null ? null : profile.Model)
                    .SetProperty(item => item.Variant, profile == null ? null : profile.Variant)
                    .SetProperty(item => item.Revision, item => item.Revision + 1), token);
        if (count != 1) throw Conflict();
        return await ReadCase(projectId, pluginId, purpose, address, token);
    }

    private async Task<PluginAiProfile> ReadCase(Guid projectId, string pluginId, string purpose, string address, CancellationToken token)
    {
        var rows = await db.PluginAiProfiles.AsNoTracking().Where(item => item.ProjectId == projectId && item.PluginId == pluginId && item.Purpose == purpose &&
            (item.Directory == "" || item.Directory == address)).ToListAsync(token);
        var exact = rows.SingleOrDefault(item => item.Directory == address);
        var selected = Pair(exact?.Model, exact?.Variant);
        if (selected is not null) return new(selected, address == "" ? "case" : "worktree", true, exact!.Revision);
        var parent = rows.SingleOrDefault(item => item.Directory == "");
        var inherited = Pair(parent?.Model, parent?.Variant);
        if (inherited is not null) return new(inherited, "case", false, exact?.Revision ?? 0);
        var baseline = await ReadAsync(projectId, token);
        return new(baseline.Profile, baseline.Profile is null ? "unset" : "project", false, exact?.Revision ?? 0);
    }

    private async Task Validate(AiProfile? profile, long revision, CancellationToken token)
    {
        if (revision < 0) throw new ArgumentException("Некорректная версия настройки.");
        if (profile is null) return;
        if (string.IsNullOrWhiteSpace(profile.Model) || profile.Model.Length > 256 || !profile.Model.Contains('/') || profile.Model.Any(char.IsControl) ||
            profile.Variant is null || profile.Variant.Length > 128 || profile.Variant.Any(char.IsControl)) throw new ArgumentException("Укажите модель с провайдером и поддерживаемый вариант размышлений.");
        var catalog = await models.ListAvailableModelsAsync(token);
        var model = catalog.SingleOrDefault(item => item.Id == profile.Model);
        if (model is null || profile.Variant != "" && !model.Variants.Contains(profile.Variant))
            throw new ArgumentException("Модель или вариант размышлений недоступны. Обновите каталог и выберите доступный профиль; автоматической подмены нет.");
    }

    private async Task DemandAccess(Guid projectId, string pluginId, string purpose, CancellationToken token)
    {
        await DemandProject(projectId, token);
        if (!Regex.IsMatch(purpose, "^[a-z][a-z0-9-]{0,79}$")) throw new ArgumentException("Некорректный сценарий AI-профиля.");
        if (!await availability.EnabledAsync(pluginId, projectId, token)) throw new UnauthorizedAccessException("Плагин не загружен, отключён или недоступен в этом проекте. Проверьте настройки плагинов.");
    }
    private async Task DemandProject(Guid id, CancellationToken token)
    {
        if (!await db.Projects.AnyAsync(item => item.Id == id, token)) throw new KeyNotFoundException();
    }
    private static AiProfile? Pair(string? model, string? variant) => model is null ? null : new(model, variant ?? "");
    private static InvalidOperationException Conflict() => new("Настройка изменена в другой вкладке. Перечитайте её перед сохранением; ваш выбор сохранён в форме.");
    private static string Address(string? directory)
    {
        if (string.IsNullOrEmpty(directory)) return "";
        if (directory.Length > 2048 || directory.Any(char.IsControl) || !Path.IsPathFullyQualified(directory)) throw new ArgumentException("Укажите абсолютный путь worktree.");
        var address = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)).Replace('\\', '/');
        return OperatingSystem.IsWindows() ? address.ToUpperInvariant() : address;
    }
}
