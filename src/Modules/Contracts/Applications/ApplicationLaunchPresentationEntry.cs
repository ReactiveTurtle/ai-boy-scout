namespace ModuleContracts.Applications;

/// <summary>Статическое место компонента в компактном индикаторе провайдера, не разрешение запуска.</summary>
/// <param name="Component">Точное имя компонента; порядок записей задаёт порядок индикаторов.</param>
/// <param name="Infrastructure">Показывать вне основной группы как инфраструктуру, сохраняя управление и предупреждения.</param>
public sealed record ApplicationLaunchPresentationEntry(string Component, bool Infrastructure = false);
