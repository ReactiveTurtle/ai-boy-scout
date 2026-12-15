namespace TodoGraph.Api.Applications;

internal static class ApplicationStartComposition
{
    public static void ValidateProfile(ApplicationProfile profile)
    {
        if (profile.StartComponents is not { } components)
        {
            if (profile.IndependentComponents) throw new ArgumentException("Для независимого запуска объявите компоненты и их service scripts.");
            return;
        }
        if ((!profile.IndependentComponents && profile.Services.Length != 1) || components.Length is < 1 or > 16)
            throw new ArgumentException("Для ручного выбора укажите один координатор и от 1 до 16 компонентов.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var component in components)
            if (component?.Name is not { Length: > 0 and <= 64 } name || !char.IsAsciiLetter(name[0]) ||
                name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')) || !names.Add(name))
                throw new ArgumentException("Укажите уникальные имена компонентов: латинские буквы, цифры, дефис или подчёркивание; первый символ — буква.");

        foreach (var component in components)
        {
            var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (component.Requires is null || component.Requires.Any(name => name is null || !names.Contains(name) ||
                name.Equals(component.Name, StringComparison.OrdinalIgnoreCase) || !required.Add(name)))
                throw new ArgumentException($"Проверьте зависимости компонента «{component.Name}»: нужны уникальные имена других компонентов профиля.");
        }
        if (profile.IndependentComponents)
        {
            if (profile.Services.Length != components.Length || !profile.Services.Select(service => service.Name).ToHashSet(StringComparer.Ordinal).SetEquals(components.Select(component => component.Name)))
                throw new ArgumentException("Для независимого запуска каждому компоненту нужен ровно один одноимённый service script.");
            var pending = components.ToDictionary(component => component.Name, component => component.Requires.ToHashSet(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
            while (pending.Count > 0)
            {
                var roots = pending.Where(item => item.Value.Count == 0).Select(item => item.Key).ToArray();
                if (roots.Length == 0) throw new ArgumentException("Зависимости независимых компонентов содержат цикл.");
                foreach (var root in roots) pending.Remove(root);
                foreach (var requirements in pending.Values) requirements.ExceptWith(roots);
            }
        }
    }

    public static string[]? Resolve(ApplicationProfile profile, string[]? requested)
    {
        if (profile.IndependentComponents) throw new InvalidOperationException("Этот профиль управляется отдельными кнопками компонентов. Единый Start не запускает их неявно.");
        if (profile.StartComponents is not { } components)
            return requested is null ? null : throw new ArgumentException("Этот профиль не поддерживает ручной выбор компонентов.");
        if (requested is not { Length: > 0 })
            throw new ArgumentException("Выберите хотя бы один компонент для запуска.");

        var available = components.ToDictionary(component => component.Name, StringComparer.OrdinalIgnoreCase);
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in requested)
        {
            if (name is null || !available.TryGetValue(name, out var component))
                throw new ArgumentException("Выбран неизвестный компонент. Обновите список компонентов в профиле.");
            if (!selected.Add(component.Name))
                throw new ArgumentException($"Выберите «{component.Name}» только один раз.");
        }
        var ordered = components.Where(component => selected.Contains(component.Name)).ToArray();
        foreach (var component in ordered)
            if (component.Requires.Where(name => !selected.Contains(name)).ToArray() is { Length: > 0 } missing)
                throw new ArgumentException($"Для «{component.Name}» дополнительно выберите: {string.Join(", ", missing)}.");
        return ordered.Select(component => component.Name).ToArray();
    }
}
