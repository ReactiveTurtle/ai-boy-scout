using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

/// <summary>Host-supported UI extension points, independent of installed packages.</summary>
public static class PluginUiSlots
{
    public static bool RequiresTitle(string slot) => slot is "worktree.tab" or "project.tab" or "worktree.panel";
    internal static void ValidateContributions(JsonElement manifest)
    {
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var contributions in manifest.EnumerateObject().Where(property => property.Name.Equals("contributions", StringComparison.OrdinalIgnoreCase)).Select(property => property.Value))
        foreach (var item in contributions.ValueKind == JsonValueKind.Array ? contributions.EnumerateArray() : Enumerable.Empty<JsonElement>())
        {
            if (item.ValueKind != JsonValueKind.Object) throw new InvalidDataException("UI contribution must be an object.");
            foreach (var property in item.EnumerateObject())
            {
                if (property.Name.Equals("optionalInformation", StringComparison.OrdinalIgnoreCase))
                {
                    if (property.Name != "optionalInformation" || property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                        item.EnumerateObject().Count(field => field.Name.Equals("slot", StringComparison.OrdinalIgnoreCase)) != 1 ||
                        !item.TryGetProperty("slot", out var target) || target.ValueKind != JsonValueKind.String || target.GetString() != "repository.row-tags")
                        throw new InvalidDataException("Use the exact optionalInformation boolean field on repository.row-tags only.");
                }
                else if (property.Name.ToLowerInvariant() is not ("slot" or "entry" or "element" or "order" or "title" or "aliases"))
                    throw new InvalidDataException($"Unknown UI contribution field: {property.Name}.");
            }
            if (item.EnumerateObject().Any(property => property.Name != "aliases" && property.Name.Equals("aliases", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Use the exact aliases contribution field name.");
            if (!item.TryGetProperty("aliases", out var aliases)) continue;
            if (!item.TryGetProperty("slot", out var slot) || slot.ValueKind != JsonValueKind.String || slot.GetString() != "worktree.tab" || aliases.ValueKind != JsonValueKind.Array || aliases.GetArrayLength() > 8)
                throw new InvalidDataException("aliases must be an array of at most 8 strings on worktree.tab only.");
            foreach (var alias in aliases.EnumerateArray())
                if (alias.ValueKind != JsonValueKind.String || alias.GetString() is not { } value || !Regex.IsMatch(value, "^[a-z][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant) || value is "work" or "changes" || !claimed.Add(value))
                    throw new InvalidDataException("Invalid, reserved or duplicate worktree.tab alias; use unique lowercase simple keys up to 64 characters, excluding work/changes and plugin:* keys.");
        }
    }
    internal static bool SameContributions(IReadOnlyList<PluginContribution>? before, IReadOnlyList<PluginContribution>? after) =>
        (before ?? []).Count == (after ?? []).Count && (before ?? []).Zip(after ?? []).All(pair =>
            pair.First.Slot == pair.Second.Slot && pair.First.Entry == pair.Second.Entry && pair.First.Element == pair.Second.Element &&
            pair.First.Order == pair.Second.Order && pair.First.Title == pair.Second.Title && pair.First.OptionalInformation == pair.Second.OptionalInformation &&
            (pair.First.Aliases ?? []).SequenceEqual(pair.Second.Aliases ?? [], StringComparer.Ordinal));

    internal static IEnumerable<PluginContribution> Ordered(PluginManifest manifest) => (manifest.Contributions ?? [])
        .OrderBy(item => item.Order).ThenBy(item => item.Slot, StringComparer.Ordinal).ThenBy(item => item.Element, StringComparer.Ordinal); // pluginId is constant within this projection.
    internal static JsonArray ProjectContributions(PluginManifest manifest) => new(Ordered(manifest).Select(ui =>
    {
        var value = new JsonObject
        { ["slot"] = ui.Slot, ["entry"] = $"/api/plugins/{manifest.Id}/assets/{ui.Entry}?v={manifest.Version}", ["element"] = ui.Element, ["order"] = ui.Order, ["title"] = ui.Title,
          ["aliases"] = new JsonArray((ui.Aliases ?? []).Select(alias => (JsonNode?)JsonValue.Create(alias)).ToArray()) };
        if (ui.OptionalInformation) value["optionalInformation"] = true;
        return (JsonNode?)value;
    }).ToArray());
    public static JsonArray Catalog() => new(
        Slot("page", "Страница и меню", "global", "Отдельная страница /extensions/<id> и пункт меню; только общие пакеты."),
        Slot("plugin.settings", "Настройки плагина", "global", "Содержимое настроек установленного пакета."),
        Slot("project.tab", "Вкладка проекта", "project", "Именованная вкладка проекта; обязателен title.", true),
        Slot("project.content", "Экран проекта", "project", "Содержимое /projects/<projectId>/content: плагин владеет заголовком, навигацией и разделами. Контекст не требует worktree. Отсутствующий или отключённый владелец не подменяется встроенным экраном; управление плагинами остаётся доступно отдельно."),
        Slot("repository.content", "Содержимое репозитория", "project", "Плагинное содержимое страницы репозитория. Владелец рисует список, его заголовок и общие действия; встроенного fallback нет."),
        Slot("repository.toolbar", "Действия репозитория", "project", "Панель действий репозитория проекта."),
        Slot("repository.row-actions", "Видимые действия строки worktree", "worktree", "Кнопки непосредственно возле worktree внутри списка владельца."),
        Slot("repository.row-tags", "Теги строки worktree", "worktree", "Короткие подписанные индикаторы в единой горизонтальной полосе списка. Цвет дополняет текст, не заменяет его. Контекст tree — данные, не разрешения. Ошибки и требующие решения действия размещайте в repository.row-actions, не скрывайте в тегах."),
        Slot("repository.row-menu", "Дополнительные действия worktree", "worktree", "Второстепенные действия в меню строки worktree. Основные действия, ошибки и запросы решения остаются в repository.row-actions."),
        Slot("repository.row-details", "Дополнительная информация worktree", "worktree", "Необязательная информация под подписанной кнопкой Информация в строке списка. UI монтируется при раскрытии, снимается при закрытии; сохраняйте нужные данные у владельца. Не размещайте здесь требуемые решения и основные действия. Контекст tree — данные, не разрешения."),
        Slot("worktree.toolbar", "Действия worktree", "worktree", "Панель независимых действий текущего worktree."),
        Slot("worktree.commit", "Коммит worktree", "worktree", "Действие коммита в панели worktree."),
        Slot("worktree.changes", "Изменения worktree", "worktree", "Содержимое раздела изменений worktree."),
        Slot("changes.toolbar", "Действия просмотра изменений", "worktree", "Видимые общие действия внутри плагина просмотра изменений."),
        FileActions(),
        Slot("worktree.tab", "Вкладка worktree", "worktree", "Именованная вкладка worktree; обязателен title.", true),
        Slot("worktree.panel", "Панель внутри worktree", "worktree", "Именованная независимая панель worktree; обязателен title.", true),
        Slot("worktree.remarks", "Источник замечаний", "worktree", "Источник общей вкладки замечаний по публичному remarks-протоколу."),
        Slot("development.dialog", "Диалог разработки", "worktree", "Диалог разработки с host-owned toolbar/process projection."));

    private static JsonObject FileActions()
    {
        var value = Slot("changes.file-actions", "Действия выбранного файла", "worktree", "Видимые действия внутри просмотра выбранного файла. file: id/path/comparison/version — данные, не разрешения; version проверяется владельцем перед действием.");
        value["requiredContextFields"] = new JsonArray("projectId", "directory", "file");
        value["contextFields"]!.AsArray().Add("file"); return value;
    }
    private static JsonObject Slot(string id, string title, string context, string description, bool titleRequired = false) => new()
    { ["id"] = id, ["title"] = title, ["context"] = context, ["description"] = description, ["titleRequired"] = titleRequired,
      ["ordering"] = "Within each slot, order ascending; ties compare the technical tuple (pluginId, slot, element), each component ordinal. No allocated position, user reorder or persistence.",
      ["aliases"] = id == "worktree.tab" ? new JsonObject { ["maximum"] = 8, ["pattern"] = "^[a-z][a-z0-9-]{0,63}$", ["reserved"] = new JsonArray("work", "changes", "plugin:*"), ["conflicts"] = "All conflicting packages are refused before code execution; aliases must be unique across the loaded catalog." } : null,
      ["contextFields"] = context == "global" ? new JsonArray() : context == "project" ? new JsonArray("projectId", "active", "epoch") : new JsonArray("projectId", "directory", "active", "epoch"),
      ["lifecycle"] = "Host manages attach/detach and availability; plugin owns content. Discovery does not activate a contribution." };
}
