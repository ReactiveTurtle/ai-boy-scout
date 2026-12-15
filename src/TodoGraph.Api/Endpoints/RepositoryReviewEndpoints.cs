namespace TodoGraph.Api.Endpoints;

/// <summary>Retired API tombstone, not an owner-specific integration or dynamic write alias.
/// Current sources are discovered through the generic plugin catalogue/slots.
/// There is deliberately no store, business rule, native-session or database fallback.</summary>
public static class RepositoryReviewEndpoints
{
    public static IEndpointRouteBuilder MapRepositoryReviewEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = GitEndpointAccess.CreateGroup(endpoints, "/api/projects/{projectId:guid}/git/review");
        group.MapMethods("/{**reviewPath}", ["GET", "POST"], () => Results.Json(new System.Text.Json.Nodes.JsonObject {
            ["code"] = "RepositoryReviewApiRetired", ["error"] = "Встроенный API замечаний выведен из эксплуатации. Откройте динамически подключённый источник замечаний; его публичные операции доступны через каталог плагинов. Архив сохранён, чтение/запись в обход владельца запрещены." }, statusCode: StatusCodes.Status410Gone));
        return endpoints;
    }
}
