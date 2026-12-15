using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;

namespace SessionManagement;

/// <summary>Provider integration belongs to the session module, not consumers.
/// No protocol/registry fallback or arbitrary native IDs. Only explicit trusted
/// host read tools may be added to deny-all; no native tools or shell.</summary>
internal sealed class ReadOnlyChatRuns(IChatSessions chats, ISessionTransport transport) : IReadOnlyChatRuns
{
    public async Task<string> RunAsync(ReadOnlyChatRunRequest request, Func<Task> beforeSubmit, Func<Task> guard, CancellationToken token)
    {
        if (request.ChatId == Guid.Empty || !Path.IsPathFullyQualified(request.Directory) || string.IsNullOrWhiteSpace(request.InstructionKey) || request.InstructionKey.Length > 200 ||
            string.IsNullOrWhiteSpace(request.Instructions) || request.Instructions.Length > 32768 || string.IsNullOrWhiteSpace(request.InputId) || request.InputId.Length > 250 ||
            string.IsNullOrWhiteSpace(request.Context) || request.Context.Length > 131072 || string.IsNullOrWhiteSpace(request.Model) || request.Model.Length > 256 ||
            request.Model.IndexOf('/') is var slash && (slash < 1 || slash == request.Model.Length - 1) || request.Variant?.Length > 128)
            throw new ReadOnlyChatGuardException("Недопустимый контракт защищённого read-only запуска.");
        await guard();
        if (request.Tools.Count > 8 || request.Tools.Any(tool => !System.Text.RegularExpressions.Regex.IsMatch(tool.Name, "^[a-z][a-z0-9_]{0,39}$") ||
                string.IsNullOrWhiteSpace(tool.Description) || tool.Description.Length > 8000 || tool.InputSchema.ToJsonString().Length > 8000) || request.Tools.Select(tool => tool.Name).Distinct().Count() != request.Tools.Count)
            throw new ReadOnlyChatGuardException("Неверный каталог read-only инструментов.");
        var registered = await chats.GetAsync(request.ChatId, token) ?? throw new ReadOnlyChatGuardException("ChatId отсутствует в реестре SessionManagement.");
        if (!Same(registered.Directory, request.Directory)) throw new ReadOnlyChatGuardException("Чат перемещён из исходного каталога. Результат не присваивается операции.");
        using var native = await transport.ConnectChatAsync(request.ChatId, token);
        var session = "api/session/" + Uri.EscapeDataString(native.NativeSessionId);
        var entries = "api/experimental/session/" + Uri.EscapeDataString(native.NativeSessionId) + "/instructions/entries";
        var toolPrefix = ReadOnlyChatToolBridge.NameFor(native.NativeSessionId, request.InputId) + "_";
        var toolNames = request.Tools.Select(tool => toolPrefix + tool.Name).ToHashSet(StringComparer.Ordinal);
        var denied = new JsonArray(new JsonObject { ["action"] = "*", ["resource"] = "*", ["effect"] = "deny" });
        var allowed = denied.DeepClone().AsArray();
        foreach (var name in toolNames.Order(StringComparer.Ordinal)) allowed.Add(new JsonObject { ["action"] = name, ["resource"] = "*", ["effect"] = "allow" });
        var ownsInput = false;
        var admissionPossible = false;
        try
        {
            await Permissions(allowDenied: true);
            if (!request.MaySubmit) { await Instructions(); await Model(); }
            var state = await Observe();
            if (state.HasInput || state.Queued) { await Instructions(); await Model(); }
            if (state.Answer is { } existing) return existing;
            await using var bridge = request.Tools.Count == 0 ? null : new ReadOnlyChatToolBridge(native, request, async () => { await guard(); await Permissions(); await Instructions(); await Model(); }, token);
            try
            {
                if (bridge is not null)
                {
                    try { await bridge.ConnectAsync(request.Directory, token); }
                    catch (Exception error) when (error is System.Net.WebSockets.WebSocketException or HttpRequestException || error is OperationCanceledException && !token.IsCancellationRequested)
                    { throw new ReadOnlyChatToolsUnavailableException("Не подключены инструменты исследования. Проверьте доступность службы и поддержку client-MCP; затем проверьте исходную сессию. Новый prompt не отправлен, обход через shell запрещён."); }
                    await guard(); await Permissions(allowDenied: true);
                    using var granted = await native.Client.PatchAsJsonAsync(session, new { permissions = allowed }, token); granted.EnsureSuccessStatusCode();
                    await Permissions();
                }
                if (!state.HasInput && !state.Queued)
                {
                    if (!request.MaySubmit) throw new ReadOnlyChatGuardException("Исход прежней отправки неизвестен: input/очередь не найдены. Новая отправка запрещена.");
                    var split = request.Model.IndexOf('/');
                    var model = new JsonObject { ["providerID"] = request.Model[..split], ["id"] = request.Model[(split + 1)..] };
                    if (!string.IsNullOrWhiteSpace(request.Variant)) model["variant"] = request.Variant;
                    using (var configured = await native.Client.PostAsJsonAsync(session + "/model", new { model }, token)) configured.EnsureSuccessStatusCode();
                    using (var instructed = await native.Client.PutAsJsonAsync(entries + "/" + Uri.EscapeDataString(request.InstructionKey), new { value = request.Instructions }, token)) instructed.EnsureSuccessStatusCode();
                    await Instructions(); await Permissions(); await Model(); await guard(); await beforeSubmit();
                    // Callback failure does not own a native input. Once POST starts,
                    // however, even cancellation/transport loss cannot disprove admission.
                    admissionPossible = true;
                    using var admitted = await native.Client.PostAsJsonAsync(session + "/prompt", new { id = request.InputId, text = request.Context, delivery = "queue", resume = true }, token);
                    admitted.EnsureSuccessStatusCode();
                }
                while (true)
                {
                    bridge?.DemandConnected();
                    await guard(); await Permissions(); await Instructions(); await Model();
                    state = await Observe();
                    if (state.Answer is { } answer) return answer;
                    var info = (await native.Client.GetFromJsonAsync<JsonObject>(session, token))?["data"];
                    if (info?["outcome"]?.GetValue<string>() is "failed" or "interrupted") throw new ReadOnlyChatModelFailureException("Исходная read-only сессия завершилась без допустимого ответа. Другая модель не подставляется.");
                    if (!state.HasInput && !state.Queued) throw new ReadOnlyChatGuardException("Отправка input не подтверждена. Проверьте исходную сессию без повторной отправки.");
                    await Task.Delay(700, token);
                }
            }
            finally
            {
                if (bridge is not null)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    try { using var revoked = await native.Client.PatchAsJsonAsync(session, new { permissions = denied }, cleanup.Token); revoked.EnsureSuccessStatusCode(); }
                    catch (Exception error) when (error is HttpRequestException or OperationCanceledException) { System.Diagnostics.Trace.TraceError("Read-only tools disconnected; permission cleanup failed: {0}", error.GetType().Name); }
                }
            }
        }
        catch (Exception) when (request.InterruptOnFailure && (ownsInput || admissionPossible))
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                var current = await chats.GetAsync(request.ChatId, cleanup.Token);
                if (current is null || !Same(current.Directory, request.Directory))
                    throw new ReadOnlyChatGuardException("Каталог зарегистрированного чата изменён.");
                // Use only the captured registered connection. Never reconnect to
                // another provider/session or trust a partial/foreign history read.
                await Permissions(allowDenied: true, cancellation: cleanup.Token);
                await Instructions(cleanup.Token); await Model(cleanup.Token);
                var currentState = await Read(cleanup.Token);
                if (!admissionPossible && !currentState.HasInput && !currentState.Queued)
                    throw new ReadOnlyChatGuardException("Исходный input больше не подтверждён.");
                using var interrupted = await native.Client.PostAsync(session + "/interrupt?resume=false", null, cleanup.Token);
                interrupted.EnsureSuccessStatusCode();
            }
            catch (Exception error)
            {
                // Do not leak provider messages, paths, credentials or native IDs;
                // cleanup failure must never replace the original run exception.
                System.Diagnostics.Trace.TraceError("Read-only interruption cleanup failed: {0}", error.GetType().Name);
            }
            throw;
        }
        async Task Permissions(bool allowDenied = false, CancellationToken? cancellation = null)
        {
            var data = (await native.Client.GetFromJsonAsync<JsonObject>(session, cancellation ?? token))?["data"];
            if (data?["id"]?.GetValue<string>() != native.NativeSessionId || data["location"]?["directory"]?.GetValue<string>() is not { } directory || !Same(directory, request.Directory) ||
                !(JsonNode.DeepEquals(data["permissions"], allowed) || allowDenied && JsonNode.DeepEquals(data["permissions"], denied)))
                throw new ReadOnlyChatGuardException("Права или каталог read-only сессии изменены. Допустимы только исходные host-инструменты; shell/расширение прав не принимаются.");
        }
        async Task Instructions(CancellationToken? cancellation = null)
        {
            var data = (await native.Client.GetFromJsonAsync<JsonObject>(entries, cancellation ?? token))?["data"]?.AsArray();
            if (data?.SingleOrDefault(item => item?["key"]?.GetValue<string>() == request.InstructionKey)?["value"]?.GetValue<string>() != request.Instructions)
                throw new ReadOnlyChatGuardException("Канонический контракт отсутствует/изменён. Продолжение и присвоение ответа запрещены.");
        }
        async Task Model(CancellationToken? cancellation = null)
        {
            var model = (await native.Client.GetFromJsonAsync<JsonObject>(session, cancellation ?? token))?["data"]?["model"];
            var split = request.Model.IndexOf('/');
            if (model?["providerID"]?.GetValue<string>() != request.Model[..split] || model?["id"]?.GetValue<string>() != request.Model[(split + 1)..] ||
                !string.IsNullOrWhiteSpace(request.Variant) && model?["variant"]?.GetValue<string>() != request.Variant)
                throw new ReadOnlyChatGuardException("Модель/выбранный режим изменены. Подмена не принимается.");
        }
        async Task<(bool HasInput, bool Queued, string? Answer)> Observe()
        {
            var result = await Read(token);
            ownsInput |= result.HasInput || result.Queued;
            return (result.HasInput, result.Queued, Answer(result.Response, result.Queued));
        }
        async Task<(bool HasInput, bool Queued, JsonNode? Response)> Read(CancellationToken readToken)
        {
            var messages = new List<JsonNode?>(); var cursors = new HashSet<string>(StringComparer.Ordinal); string? cursor = null;
            for (var pageNumber = 0; ; pageNumber++)
            {
                if (pageNumber >= 10) throw new ReadOnlyChatGuardException("Read-only чат превысил 10 страниц; полная адресность не подтверждена.");
                var page = await native.Client.GetFromJsonAsync<JsonObject>(session + "/message?limit=100" + (cursor is null ? "&order=asc" : "&cursor=" + Uri.EscapeDataString(cursor)), readToken) ?? throw new IOException("История read-only чата недоступна.");
                messages.AddRange(page["data"]!.AsArray()); cursor = page["cursor"]?["next"]?.GetValue<string>();
                if (cursor is null) break;
                if (!cursors.Add(cursor)) throw new ReadOnlyChatGuardException("Session API повторил cursor.");
            }
            var inputs = messages.Where(item => item?["type"]?.GetValue<string>() == "user").ToArray();
            if (inputs.Length > 1 || inputs.Any(item => item?["id"]?.GetValue<string>() != request.InputId || item?["text"]?.GetValue<string>() != request.Context || Attachments(item)))
                throw new ReadOnlyChatGuardException("В read-only чате появился посторонний input/контекст. Ответ не присваивается.");
            if (messages.Any(item => item?["type"]?.GetValue<string>() is "synthetic" or "shell" or "skill" || item?["content"] is JsonArray parts && parts.Any(part => part?["type"]?.GetValue<string>() == "tool" &&
                (part["name"]?.GetValue<string>() is not { } name || !toolNames.Contains(name)))))
                throw new ReadOnlyChatGuardException("В read-only чате обнаружены инструменты или посторонняя работа.");
            var queue = (await native.Client.GetFromJsonAsync<JsonObject>(session + "/inbox", readToken))?["data"]?.AsArray() ?? throw new IOException("Очередь read-only чата недоступна.");
            if (queue.Count > 1 || queue.Any(item => item?["type"]?.GetValue<string>() != "user" || item?["id"]?.GetValue<string>() != request.InputId || item?["payload"]?["text"]?.GetValue<string>() != request.Context || Attachments(item?["payload"])))
                throw new ReadOnlyChatGuardException("В очереди read-only чата есть посторонний input.");
            var response = messages.LastOrDefault(item => item?["type"]?.GetValue<string>() == "assistant");
            if (response is not null && (inputs.Length != 1 || messages.IndexOf(response) <= messages.IndexOf(inputs[0])))
                throw new ReadOnlyChatGuardException("Ответ не следует за единственным исходным input.");
            return (inputs.Length == 1, queue.Count == 1, response);
        }
        string? Answer(JsonNode? response, bool queued)
        {
            if (response is null || queued) return null;
            if (response["error"] is not null) throw new ReadOnlyChatModelFailureException("Модель завершилась с ошибкой. Проверьте исходную сессию; автоматической подмены нет.");
            if (response["time"]?["completed"] is null) return null;
            if (response["finish"]?.GetValue<string>() == "tool-calls")
            {
                if (toolNames.Count > 0) return null;
                throw new ReadOnlyChatGuardException("Read-only сессия запросила инструменты.");
            }
            var texts = response["content"]!.AsArray().Where(part => part?["type"]?.GetValue<string>() == "text").ToArray();
            // Native progress and final output may be separate parts of ONE
            // assistant message. Never prepend commentary to structured output.
            var final = texts.Where(part => part?["native"]?["phase"]?.GetValue<string>() == "final_answer").ToArray();
            var selected = final.Length > 0 ? final : texts.Where(part => part?["native"]?["phase"] is null).ToArray();
            if (selected.Length == 0) throw new ReadOnlyChatModelFailureException("Сессия завершилась без итогового текста: commentary не является ответом. Исходный input не повторяется.");
            return string.Concat(selected.Select(part => part!["text"]!.GetValue<string>()));
        }
    }
    private static bool Attachments(JsonNode? item) => new[] { "files", "agents", "skills" }.Any(key => item?[key] is JsonArray { Count: > 0 });
    private static bool Same(string left, string right) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
