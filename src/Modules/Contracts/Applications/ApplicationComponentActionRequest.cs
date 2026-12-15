namespace ModuleContracts.Applications;

/// <summary>Адрес отдельного действия и точный host-owned snapshot; callback не заменяет durable admission.</summary>
/// <param name="OperationId">UUID исходной операции; не разрешение и не автоматически идемпотентный вызов.</param>
/// <param name="ActionId">Идентификатор действия из актуальной декларации провайдера.</param>
/// <param name="ExpectedContract">Точная согласованная версия семантики действия.</param>
/// <param name="Service">Контекст одного компонента без произвольной новой команды или пути.</param>
public sealed record ApplicationComponentActionRequest(Guid OperationId, string ActionId, string ExpectedContract, ApplicationServiceLaunchRequest Service);
