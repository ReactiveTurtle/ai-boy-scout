using ModuleContracts.Applications;

namespace TodoGraph.Plugins.Host;

// Mandatory host boundary. No project IDs, component names, commands or executable paths are inferred here.
internal static class ApplicationComponentActionContracts
{
    internal static IReadOnlyList<ApplicationComponentAction> Snapshot(IReadOnlyList<ApplicationComponentAction> actions)
    {
        var count = actions?.Count ?? -1;
        if (actions is null || count is < 0 or > 16) throw new InvalidOperationException("Провайдер должен объявить до 16 действий компонентов.");
        var result = new List<ApplicationComponentAction>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < count; index++)
        {
            var action = actions[index];
            if (action is null || !Id(action.Id) || !Component(action.Component) || !Text(action.Title, 80) ||
                !Text(action.Description, 1000) || !Text(action.Contract, 128) || !keys.Add(action.Component + ":" + action.Id))
                throw new InvalidOperationException("Декларация действия компонента неполна, превышает лимит или содержит повтор.");
            result.Add(new(Copy(action.Id), Copy(action.Component), Copy(action.Title), Copy(action.Description), Copy(action.Contract)));
        }
        return result.AsReadOnly();
    }

    internal static ApplicationComponentActionRequest Capture(ApplicationComponentActionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var service = request.Service;
        if (request.OperationId == Guid.Empty || !Id(request.ActionId) || !Text(request.ExpectedContract, 128) || service is null ||
            !Component(service.ComponentName) || service.ServiceName != service.ComponentName || service.Ports is null || service.Ports.Count > 16 ||
            service.Ports.Any(port => port is < 1 or > 65535) || service.Ports.Distinct().Count() != service.Ports.Count ||
            service.SelectedComponents is not { Count: 1 } || service.SelectedComponents[0] != service.ComponentName)
            throw new InvalidOperationException("Передайте UUID, действие, точный contract и snapshot ровно одного компонента.");
        return request with { Service = service with { Ports = Array.AsReadOnly(service.Ports.ToArray()),
            SelectedComponents = Array.AsReadOnly(service.SelectedComponents.ToArray()) } };
    }

    internal static void Demand(IApplicationLaunchProvider provider, ApplicationComponentActionRequest request)
    {
        var actions = Snapshot(provider.ComponentActions);
        if (!provider.SupportsIndependentComponents || !actions.Any(action => action.Component == request.Service.ComponentName &&
            action.Id == request.ActionId && action.Contract == request.ExpectedContract))
            throw new InvalidOperationException("Действие или его contract не объявлены этим провайдером для компонента. Перечитайте предложение; Start не вызывается.");
    }

    private static bool Text(string? value, int limit) => !string.IsNullOrWhiteSpace(value) && value.Length <= limit && !value.Any(char.IsControl);
    private static bool Id(string? value) => value is { Length: > 0 and <= 48 } && value[0] is >= 'a' and <= 'z' &&
        value.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
    private static bool Component(string? value) => value is { Length: > 0 and <= 64 } && char.IsAsciiLetter(value[0]) &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
    private static string Copy(string value) => new(value.AsSpan());
}
