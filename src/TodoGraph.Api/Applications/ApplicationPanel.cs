using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.Applications;

// Metadata only: no commands, templates, arbitrary URLs or executable code.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApplicationLaunchPreset(Guid Id, string Title, string[]? Components);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApplicationPanelDefinition(ApplicationLaunchPreset[] Launches)
{
    // Null is an old/partial writer: preserve saved checks. [] explicitly clears them.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApplicationHttpCheck[]? Checks { get; init; }
    public static readonly ApplicationPanelDefinition Empty = new([]);
    public void Validate()
    {
        if (Launches is null || Launches.Length > 16 || Launches.Any(item => item is null || item.Id == Guid.Empty ||
            string.IsNullOrWhiteSpace(item.Title) || item.Title.Length > 120) || Launches.Select(item => item.Id).Distinct().Count() != Launches.Length ||
            Launches.Select(item => item.Title.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Launches.Length)
            throw new ArgumentException("Укажите до 16 сценариев с уникальными ID и названиями до 120 символов.");
        if (Checks is { } checks)
        {
            if (checks.Length > 8 || checks.Any(check => check is null) || checks.Select(check => check.Id).Distinct().Count() != checks.Length)
                throw new ArgumentException("Укажите до 8 HTTP-проверок с уникальными ID.");
            foreach (var check in checks) check.Validate();
            if (checks.Select(check => check.Title.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != checks.Length)
                throw new ArgumentException("Названия HTTP-проверок должны быть уникальными.");
        }
    }
    public ApplicationPanelDefinition ResolveLaunches(ApplicationProfile profile)
    {
        Validate();
        if (Launches.Length > 0 && profile.Services.Length == 0) throw new ArgumentException("Сначала подготовьте управляемый запуск приложения проекта.");
        return new(Launches.Select(item => item with { Title = item.Title.Trim(), Components = ApplicationStartComposition.Resolve(profile, item.Components) }).ToArray()) { Checks = Checks };
    }
    public ApplicationHttpCheck[] ResolveChecks(ApplicationProfile profile)
    {
        Validate();
        return (Checks ?? []).Select(check =>
        {
            var service = profile.Services.SingleOrDefault(item => item.Name.Equals(check.Service, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Сервис HTTP-проверки «{check.Title}» отсутствует в профиле.");
            var component = check.Component is null ? null : (profile.StartComponents?.SingleOrDefault(item => item.Name.Equals(check.Component, StringComparison.OrdinalIgnoreCase))?.Name
                ?? throw new ArgumentException($"Компонент HTTP-проверки «{check.Title}» отсутствует в профиле."));
            return check with { Title = check.Title.Trim(), Service = service.Name, Component = component };
        }).ToArray();
    }
    public ApplicationPanelDefinition Resolve(ApplicationProfile profile) => ResolveLaunches(profile) with { Checks = ResolveChecks(profile) };
}
public sealed record ApplicationPanelView(long Revision, string ProfileVersion, ApplicationPanelDefinition Definition, string? UnavailableReason)
{
    public string? ReadinessUnavailableReason { get; init; }
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveApplicationPanel(long ExpectedRevision, string ExpectedProfileVersion, ApplicationPanelDefinition Definition);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StartApplicationPreset(Guid PresetId, long ExpectedRevision, string ExpectedProfileVersion);
public sealed record ApplicationPresetOrigin(Guid Id, string Title, long PanelRevision);

public sealed class ApplicationPanelStore(TodoGraphDbContext db, TaskApplicationRuntime runtime)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public async Task<ApplicationPanelView> ReadAsync(Project project, CancellationToken token)
    {
        var row = await db.ProjectApplicationPanels.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == project.Id, token);
        var definition = row is null ? ApplicationPanelDefinition.Empty : JsonSerializer.Deserialize<ApplicationPanelDefinition>(row.DefinitionJson, Json)
            ?? throw new InvalidOperationException("Настройка панели повреждена.");
        definition = definition with { Checks = definition.Checks ?? [] };
        definition.Validate();
        var profile = runtime.GetProfile(project);
        string? reason = null;
        try { definition.ResolveLaunches(profile); }
        catch (ArgumentException error) { reason = "Панель не соответствует текущему запуску: " + error.Message; }
        string? readinessReason = null;
        try { definition.ResolveChecks(profile); }
        catch (ArgumentException error) { readinessReason = error.Message; }
        return new(row?.Revision ?? 0, profile.Version, definition, reason) { ReadinessUnavailableReason = readinessReason };
    }
    public async Task<ApplicationPanelView> SaveAsync(Project project, SaveApplicationPanel request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request.Definition);
        var profile = runtime.GetProfile(project);
        if (request.ExpectedProfileVersion is null || request.ExpectedProfileVersion != profile.Version)
            throw new InvalidOperationException("Профиль запуска изменился. Перечитайте его перед сохранением панели; ваш черновик не потерян.");
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        var row = await db.ProjectApplicationPanels.SingleOrDefaultAsync(item => item.ProjectId == project.Id, token);
        if ((row?.Revision ?? 0) != request.ExpectedRevision)
            throw new InvalidOperationException("Панель изменена в другом окне. Перечитайте её перед сохранением; ваш черновик не потерян.");
        var previous = row is null ? ApplicationPanelDefinition.Empty : JsonSerializer.Deserialize<ApplicationPanelDefinition>(row.DefinitionJson, Json)!;
        var definition = (request.Definition with { Checks = request.Definition.Checks ?? previous.Checks ?? [] }).Resolve(profile);
        if (row is null) { row = new() { ProjectId = project.Id }; db.ProjectApplicationPanels.Add(row); }
        row.DefinitionJson = JsonSerializer.Serialize(definition, Json); row.Revision++;
        await db.SaveChangesAsync(token);
        if (transaction is not null) await transaction.CommitAsync(token);
        return new(row.Revision, profile.Version, definition, null);
    }
    public async Task<TaskApplicationStatus> StartAsync(Project project, ProjectTask task, string? directory, StartApplicationPreset request, CancellationToken token)
    {
        var view = await ReadAsync(project, token);
        if (view.Revision != request.ExpectedRevision || request.ExpectedProfileVersion is null || view.ProfileVersion != request.ExpectedProfileVersion)
            throw new InvalidOperationException("Панель или профиль запуска изменились. Обновите статус перед выбором сценария.");
        if (view.UnavailableReason is not null) throw new InvalidOperationException(view.UnavailableReason);
        var preset = view.Definition.Launches.SingleOrDefault(item => item.Id == request.PresetId)
            ?? throw new ArgumentException("Сценарий не принадлежит панели этого проекта.");
        // No SQLite transaction crosses process startup. This accepted revision is the launch snapshot;
        // a concurrent later metadata edit cannot change its saved origin or selected components.
        return (await runtime.StartApplicationAsync(project, task, directory, preset.Components, request.ExpectedProfileVersion, new(preset.Id, preset.Title, view.Revision), token)) with { Panel = view };
    }
}
