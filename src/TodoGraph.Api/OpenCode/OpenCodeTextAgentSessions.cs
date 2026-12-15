using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;

namespace TodoGraph.Api.OpenCode;

public sealed class OpenCodeTextAgentSessions : ITextAgentSessions
{
    private readonly HttpClient http;
    private readonly string query;

    public OpenCodeTextAgentSessions(HttpClient http, IOptions<OpenCodeServerOptions> options, IHostEnvironment environment)
    {
        this.http = http;
        http.BaseAddress = options.Value.BaseUri;
        http.Timeout = TimeSpan.FromSeconds(30);
        query = "?directory=" + Uri.EscapeDataString(Path.GetFullPath(environment.ContentRootPath));
    }

    public async Task<string> CreateSessionAsync(Guid processId, string role, CancellationToken token)
    {
        using var response = await http.PostAsJsonAsync("session" + query, new
        {
            title = $"TodoGraph {role} {processId:N}",
            permission = new[] { new { permission = "*", pattern = "*", action = "deny" } },
        }, token);
        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return body.RootElement.GetProperty("id").GetString() ?? throw new InvalidOperationException("OpenCode не вернул сессию.");
    }

    public Task<string> AnswerAsync(ProcessDto process, string sessionId, string messageId, string contract, string context, CancellationToken token) =>
        AnswerWithImagesAsync(process, sessionId, messageId, contract, context, [], token);

    public async Task<string> AnswerWithImagesAsync(ProcessDto process, string sessionId, string messageId, string contract, string context,
        IReadOnlyList<OpenCodeImageInput> images, CancellationToken token)
    {
        var model = process.OpenCodeModel ?? throw new ArgumentException("Сначала настройте модель процесса.");
        var separator = model.IndexOf('/');
        if (separator <= 0 || separator == model.Length - 1) throw new ArgumentException("Некорректная модель процесса.");
        var path = "session/" + Uri.EscapeDataString(sessionId);
        var parts = new List<object> { new { type = "text", text = context } };
        parts.AddRange(images.Select(image => new { type = "file", mime = image.ContentType, filename = image.FileName,
            url = $"data:{image.ContentType};base64,{Convert.ToBase64String(image.Content)}" }));
        using (var queued = await http.PostAsJsonAsync(path + "/prompt_async" + query, new
        {
            messageID = messageId, model = new { providerID = model[..separator], modelID = model[(separator + 1)..] },
            variant = process.OpenCodeVariant, system = contract,
            parts,
        }, token)) queued.EnsureSuccessStatusCode();
        // Durable message IDs make restart/reconnect delivery idempotent through the v2 protocol adapter.
        while (true)
        {
            if (await ReadAnswerAsync(sessionId, messageId, token) is { } answer) return answer;
            await Task.Delay(500, token);
        }
    }

    public async Task<string?> ReadAnswerAsync(string sessionId, string messageId, CancellationToken token)
    {
        using var response = await http.GetAsync("session/" + Uri.EscapeDataString(sessionId) + "/message" + query, token);
        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        foreach (var message in body.RootElement.EnumerateArray().Reverse())
        {
            var info = message.GetProperty("info");
            if (!info.TryGetProperty("parentID", out var parent) || parent.GetString() != messageId) continue;
            if (info.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException("Ошибка ИИ-агента: " + error.GetRawText());
            if (!info.TryGetProperty("time", out var time) || !time.TryGetProperty("completed", out _) ||
                info.TryGetProperty("finish", out var finish) && finish.GetString() == "tool-calls") continue;
            return string.Concat(message.GetProperty("parts").EnumerateArray()
                .Where(part => part.GetProperty("type").GetString() == "text").Select(part => part.GetProperty("text").GetString()));
        }
        return null;
    }

    public async Task<bool> IsActiveAsync(string sessionId, CancellationToken token)
    {
        using var response = await http.GetAsync("session/status" + query, token);
        response.EnsureSuccessStatusCode();
        using var active = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return active.RootElement.TryGetProperty(sessionId, out _);
    }

    public async Task InterruptAsync(string sessionId, CancellationToken token)
    {
        using var response = await http.PostAsync("session/" + Uri.EscapeDataString(sessionId) + "/abort" + query, null, token);
        response.EnsureSuccessStatusCode();
        if (!await response.Content.ReadFromJsonAsync<bool>(token)) throw new InvalidOperationException("OpenCode не подтвердил остановку.");
        // Native interrupt acknowledges the signal before the foreground drain has fully unwound.
        // Do not report Stopped or start a replacement until the session is actually inactive.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            while (true)
            {
                using var status = await http.GetAsync("session/status" + query, deadline.Token);
                status.EnsureSuccessStatusCode();
                using var active = JsonDocument.Parse(await status.Content.ReadAsStringAsync(deadline.Token));
                if (!active.RootElement.TryGetProperty(sessionId, out _)) return;
                await Task.Delay(100, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new InvalidOperationException("Истекло ожидание фактической остановки сессии OpenCode."); }
    }
}
