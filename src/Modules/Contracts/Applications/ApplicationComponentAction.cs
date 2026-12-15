namespace ModuleContracts.Applications;

/// <summary>Явно объявленное конечное действие компонента, не команда shell и не разрешение на выполнение.</summary>
/// <param name="Id">Стабильный технический идентификатор действия.</param>
/// <param name="Component">Точное имя компонента сохранённого профиля.</param>
/// <param name="Title">Видимая подпись отдельной кнопки.</param>
/// <param name="Description">Смысл и последствия действия для человека.</param>
/// <param name="Contract">Версия семантики действия, повторно проверяемая перед вызовом.</param>
public sealed record ApplicationComponentAction(string Id, string Component, string Title, string Description, string Contract);
