using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace TodoGraph.TasksPlugin;

internal sealed record JiraCredentials(Uri Url, string Token, int Revision);
public sealed record JiraFilterPreview(Guid? ProjectId, int BoardId, int QuickFilterId, string SourceUrl, string Adapter, string Name, string Jql, DateTimeOffset ObservedAt, int ConnectionRevision);
public sealed record JiraSprint(int Id, string Name, string State);
public sealed record JiraSprintsPreview(Guid? ProjectId, int BoardId, string SourceUrl, IReadOnlyList<JiraSprint> Items, int StartAt, int? NextStartAt, DateTimeOffset ObservedAt, int ConnectionRevision);
internal sealed record JiraReadError(string Code, string Error);

internal sealed partial class JiraSource(JiraSettings settings, JiraReadGate gate, HttpClient http)
{
    internal async Task<JiraFilterPreview> Filter(Guid? project, string sourceUrl, CancellationToken token)
    {
        var credentials = settings.Capture(project); var source = Parse(sourceUrl, credentials.Url);
        using var slot = gate.Enter(token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var info = await Get(credentials, "/rest/api/2/serverInfo", 65536, deadline.Token);
            var root = info.RootElement;
            if (Text(root, "deploymentType", 32) != "Server" || !root.TryGetProperty("versionNumbers", out var versions) ||
                versions.ValueKind != JsonValueKind.Array || versions.GetArrayLength() < 2 || versions[0].GetInt32() != 8 || versions[1].GetInt32() != 20)
                throw Unsupported("Этот адаптер предназначен для Jira Server 8.20. Другая версия не переключается на неизвестный API автоматически.");
            using var config = await Get(credentials, "/rest/greenhopper/1.0/rapidviewconfig/editmodel.json?rapidViewId=" + source.Board, 1024 * 1024, deadline.Token);
            root = config.RootElement;
            // Explicit compatibility seam, not a recursive search for an arbitrary JQL-looking value.
            if (!root.TryGetProperty("quickFilterConfig", out var model) || model.ValueKind != JsonValueKind.Object ||
                !model.TryGetProperty("quickFilters", out var filters) || filters.ValueKind != JsonValueKind.Array || filters.GetArrayLength() > 500)
                throw Unsupported("Ответ настроек доски не содержит ожидаемую модель быстрых фильтров. Требуется проверка совместимости адаптера; фильтр не заменялся другим условием. " + DescribeShape(root));
            if (!root.TryGetProperty("id", out var rootBoard) || Number(rootBoard) != source.Board ||
                !model.TryGetProperty("rapidViewId", out var modelBoard) || Number(modelBoard) != source.Board)
                throw Unsupported("Jira не подтвердила ID выбранной доски. Данные не используются. " + DescribeShape(root));
            var matches = filters.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id) && Number(id) == source.Filter).ToArray();
            if (matches.Length != 1) throw new JiraReadFailure("JiraFilterUnavailable", "Быстрый фильтр с этим ID не найден однозначно на указанной доске. Проверьте ссылку и доступ к настройкам доски; другой фильтр не выбран.", 422);
            var filter = matches[0];
            if (!filter.TryGetProperty("query", out var query) || query.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(query.GetString()) || query.GetString()!.Length > 16000)
                throw Unsupported("Jira не подтвердила поле query выбранного фильтра. Условие не подбирается по похожим полям. " + DescribeShape(root));
            var name = Text(filter, "name", 512); var jql = query.GetString()!;
            if (filter.TryGetProperty("valid", out var valid) && valid.ValueKind != JsonValueKind.True) throw Unsupported("Jira пометила условие быстрого фильтра как некорректное. Исправьте его в Jira и повторите чтение.");
            return new(project, source.Board, source.Filter, source.Url, "greenhopper-8.20-editmodel", name, jql, DateTimeOffset.UtcNow, credentials.Revision);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or OverflowException)
        { throw Unsupported("Ответ Jira не соответствует ожидаемому формату 8.20. Требуется проверка адаптера; полный ответ и token не выводятся."); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw Unavailable(); }
        catch (Exception error) when (error is HttpRequestException or IOException) { throw Unavailable(); }
    }
    internal async Task<JiraSprintsPreview> Sprints(Guid? project, string sourceUrl, int startAt, CancellationToken token)
    {
        if (startAt < 0 || startAt > 180 || startAt % 20 != 0) throw new ArgumentException("Страница активных спринтов должна быть от 0 до 180 с шагом 20.");
        var credentials = settings.Capture(project); var source = Parse(sourceUrl, credentials.Url);
        using var slot = gate.Enter(token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var page = await Get(credentials, $"/rest/agile/1.0/board/{source.Board}/sprint?state=active&startAt={startAt}&maxResults=20", 256 * 1024, deadline.Token);
            var root = page.RootElement;
            if (root.GetProperty("startAt").GetInt32() != startAt || !root.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array || values.GetArrayLength() > 20)
                throw Unsupported("Jira не подтвердила страницу активных спринтов. Уже показанные данные сохранены.");
            var items = values.EnumerateArray().Select(item => new JiraSprint(Number(item.GetProperty("id")), Text(item, "name", 512), Text(item, "state", 32))).ToArray();
            if (items.Any(item => item.State != "active" || item.Id <= 0) || items.Select(item => item.Id).Distinct().Count() != items.Length)
                throw Unsupported("Jira вернула неожиданные или повторяющиеся активные спринты. Страница не используется.");
            var last = root.GetProperty("isLast");
            if (last.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || !last.GetBoolean() && (items.Length != 20 || startAt >= 180))
                throw Unsupported("Полнота списка спринтов не подтверждена либо достигнут предел 200. Результат не выдаётся за полный; проверьте настройки доски.");
            return new(project, source.Board, source.Url, items, startAt, last.GetBoolean() ? null : startAt + 20, DateTimeOffset.UtcNow, credentials.Revision);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        { throw Unsupported("Ответ Jira не соответствует ожидаемой странице спринтов. Уже показанные данные сохранены; повторите чтение этой области."); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw Unavailable(); }
        catch (Exception error) when (error is HttpRequestException or IOException) { throw Unavailable(); }
    }
    private async Task<JsonDocument> Get(JiraCredentials credentials, string relative, int maxBytes, CancellationToken token, JsonValueKind rootKind = JsonValueKind.Object)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(credentials.Url.AbsoluteUri.TrimEnd('/') + relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credentials.Token); request.Headers.Accept.Add(new("application/json"));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode) throw new JiraReadFailure("JiraAccessOrTransport", response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
            ? "Jira не разрешила это чтение. Проверьте подключение и доступ к указанной доске/её настройкам; данные и фильтр не изменялись. Дополнительные права автоматически не запрашиваются."
            : "Jira вернула HTTP " + (int)response.StatusCode + ". Проверьте доступность выбранного API; перенаправления и поиск обходного пути не выполняются.", upstreamStatus: (int)response.StatusCode);
        var media = response.Content.Headers.ContentType?.MediaType;
        if (media != "application/json" && media?.EndsWith("+json", StringComparison.OrdinalIgnoreCase) != true) throw Unsupported("Jira вернула не JSON. Проверьте авторизацию/адрес; HTML-страница не разбирается как данные.");
        if (response.Content.Headers.ContentLength > maxBytes) throw Unsupported("Ответ Jira превышает допустимый размер и не обрезается.");
        await using var stream = await response.Content.ReadAsStreamAsync(token); using var bytes = new MemoryStream(); var buffer = new byte[4096]; int count;
        while ((count = await stream.ReadAsync(buffer, token)) > 0) { if (bytes.Length + count > maxBytes) throw Unsupported("Ответ Jira превышает допустимый размер и не обрезается."); await bytes.WriteAsync(buffer.AsMemory(0, count), token); }
        var document = JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
        if (document.RootElement.ValueKind != rootKind) { document.Dispose(); throw Unsupported("Jira вернула неожиданный тип документа."); }
        return document;
    }
    private static (int Board, int Filter, string Url) Parse(string value, Uri configured)
    {
        if (value is null || value.Length > 2048 || !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Scheme != configured.Scheme || uri.Authority != configured.Authority || uri.AbsolutePath != configured.AbsolutePath.TrimEnd('/') + "/secure/RapidBoard.jspa")
            throw new ArgumentException("Нужна ссылка RapidBoard той Jira, которая настроена для этого проекта, без пароля и fragment. Token не отправляется по адресу из формы.");
        var query = QueryHelpers.ParseQuery(uri.Query);
        if (query.Count != 2 || !query.TryGetValue("rapidView", out var board) || board.Count != 1 || !query.TryGetValue("quickFilter", out var filter) || filter.Count != 1 ||
            !int.TryParse(board[0], NumberStyles.None, CultureInfo.InvariantCulture, out var boardId) || boardId <= 0 ||
            !int.TryParse(filter[0], NumberStyles.None, CultureInfo.InvariantCulture, out var filterId) || filterId <= 0)
            throw new ArgumentException("Ссылка должна содержать ровно один rapidView и один quickFilter с положительными числовыми ID.");
        return (boardId, filterId, configured.AbsoluteUri.TrimEnd('/') + $"/secure/RapidBoard.jspa?rapidView={boardId}&quickFilter={filterId}");
    }
    // Diagnostic output is a finite schema projection, not a JSON dump or recursive
    // property search. All labels are code-owned; even upstream property names can
    // contain secrets. Never emit scalar values, arbitrary names or exception text.
    private static string DescribeShape(JsonElement root)
    {
        var fields = new List<string> { "$=" + Shape(root) };
        foreach (var name in new[] { "id", "rapidViewId", "rapidView", "quickFilters", "quickFilterConfig", "quickFiltersConfig", "filterConfig", "model", "data", "errorMessages", "errors" })
        {
            if (!root.TryGetProperty(name, out var value))
            {
                if (name == "quickFilters") fields.Add("$.quickFilters=Missing");
                continue;
            }
            var path = "$." + name; fields.Add(path + "=" + Shape(value));
            if (name is not ("quickFilters" or "quickFilterConfig" or "quickFiltersConfig" or "model" or "data")) continue;
            if (value.ValueKind == JsonValueKind.Array) DescribeItem(value, path);
            if (value.ValueKind != JsonValueKind.Object) continue;
            foreach (var child in new[] { "id", "rapidViewId", "quickFilters", "quickFilterConfig", "quickFiltersConfig" })
            {
                if (!value.TryGetProperty(child, out var nested)) continue;
                var nestedPath = path + "." + child; fields.Add(nestedPath + "=" + Shape(nested));
                if (nested.ValueKind == JsonValueKind.Array) DescribeItem(nested, nestedPath);
            }
        }
        var summary = new System.Text.StringBuilder("Диагностика jira-editmodel-shape-v1 (только типы и количества): ");
        foreach (var field in fields)
        {
            if (summary.Length + field.Length + 2 > 3500) { summary.Append("; [projection-limit]"); break; }
            if (summary[^1] != ' ') summary.Append("; ");
            summary.Append(field);
        }
        return summary.Append('.').ToString();

        void DescribeItem(JsonElement array, string path)
        {
            if (array.GetArrayLength() == 0) return;
            var first = array[0]; fields.Add(path + "[0]=" + Shape(first));
            if (first.ValueKind != JsonValueKind.Object) return;
            foreach (var name in new[] { "id", "name", "query", "jql", "jqlQuery", "valid" })
                if (first.TryGetProperty(name, out var value)) fields.Add(path + "[0]." + name + "=" + Shape(value));
        }
        static string Shape(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Object => "Object(" + value.EnumerateObject().Count().ToString(CultureInfo.InvariantCulture) + ")",
            JsonValueKind.Array => "Array(" + value.GetArrayLength().ToString(CultureInfo.InvariantCulture) + ")",
            // Do not leak boolean values via True/False ValueKind names.
            JsonValueKind.True or JsonValueKind.False => "Boolean",
            _ => value.ValueKind.ToString()
        };
    }
    private static int Number(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var id) ? id : 0;
    private static string Text(JsonElement value, string name, int maximum) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String && text.GetString() is { } result && !string.IsNullOrWhiteSpace(result) && result.Length <= maximum ? result : throw Unsupported("Jira не вернула обязательное поле в ожидаемом формате.");
    private static JiraReadFailure Unsupported(string message) => new("JiraSourceCompatibility", message, 422);
    private static JiraReadFailure Unavailable() => new("JiraSourceUnavailable", "Чтение Jira не подтверждено. Проверьте сеть/сертификат и повторите только эту область; прежний результат не заменён пустым.", 503);
}
