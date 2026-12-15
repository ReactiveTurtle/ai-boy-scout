using System.Text.Json;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed class ConnectionVerifier(HttpClient http)
{
    public async Task VerifyConnectionAsync(GitLabAccess access, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token); budget.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(access.Server!, "api/v4/user"));
            request.Headers.Add("PRIVATE-TOKEN", access.Token);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, budget.Token);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Проверка GitLab: HTTP {(int)response.StatusCode}. Проверьте сервер и токен read_api; прежняя настройка сохранена.");
            await using var stream = await response.Content.ReadAsStreamAsync(budget.Token); using var buffer = new MemoryStream(); var chunk = new byte[8192]; int count;
            while ((count = await stream.ReadAsync(chunk, budget.Token)) > 0)
            {
                if (buffer.Length + count > 65536) throw new InvalidOperationException("Ответ проверки GitLab слишком велик; настройка не сохранена.");
                buffer.Write(chunk, 0, count);
            }
            using var data = JsonDocument.Parse(buffer.ToArray());
            if (data.RootElement.GetProperty("id").GetInt64() <= 0 || string.IsNullOrWhiteSpace(data.RootElement.GetProperty("username").GetString()))
                throw new InvalidOperationException("GitLab не подтвердил аккаунт; настройка не сохранена.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { throw new InvalidOperationException("Истекло ожидание проверки GitLab; прежняя настройка сохранена."); }
        catch (Exception error) when (error is HttpRequestException or JsonException or KeyNotFoundException or FormatException)
        { throw new InvalidOperationException("GitLab недоступен или вернул некорректный ответ проверки; прежняя настройка сохранена."); }
    }
}
