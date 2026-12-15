using System.Text.Json;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed class DiscussionCodeContexts(IPluginProjectContext projects, IGitWorktreeSummaryReader summaries, GitLabReader reader)
{
    public async Task<DiscussionCodeContext> CaptureAsync(Guid projectId, string directory, string revision,
        ReviewSnapshot snapshot, Discussion discussion, ReviewDiff diff, CancellationToken token)
    {
        var before = await PluginGit.Observe(projects, summaries, projectId, directory, token);
        var anchors = new List<CodeAnchorEvidence>(); string? warning = null;
        var groups = discussion.Notes.Where(note => note.Position is not null).GroupBy(note => note.Position!.Value.GetRawText()).ToArray();
        if (groups.Length == 0) warning = "У обсуждения нет позиции в коде; актуальность текста комментария не угадывается.";
        else if (groups.Length > 8) warning = "Больше восьми исходных позиций. Сопоставление не обрезано и не выдано за полное.";
        else
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(45));
            var cache = new Dictionary<string, CodeText>(StringComparer.Ordinal);
            var localFiles = new Dictionary<string, (CodeText Head, CodeText Index, CodeText Working)>(StringComparer.Ordinal);
            var differences = new Dictionary<string, (string State, string? Patch)>(StringComparer.Ordinal);
            try
            {
                foreach (var group in groups)
                {
                    var position = group.First().Position!.Value;
                    var path = String(position, "new_path") ?? String(position, "old_path") ?? "";
                    var head = String(position, "head_sha") ?? "";
                    if (!CodeText.SafePath(path) || !CodeText.Sha(head)) { warning = "Одна из позиций не содержит безопасного пути/полного SHA. Неподтверждённый путь не читается."; continue; }
                    var oldSide = Line(position, "new_line") is null;
                    var line = Line(position, oldSide ? "old_line" : "new_line"); var end = line;
                    if (position.TryGetProperty("line_range", out var range) && range.ValueKind == JsonValueKind.Object)
                    {
                        line = range.TryGetProperty("start", out var start) ? Line(start, oldSide ? "old_line" : "new_line") : null;
                        end = range.TryGetProperty("end", out var stop) ? Line(stop, oldSide ? "old_line" : "new_line") : null;
                    }
                    var original = await Remote(path, head);
                    var commented = oldSide ? await Remote(String(position, "old_path") ?? path, String(position, "base_sha") ?? "") : original;
                    var candidates = diff.Files.Where(file => file.OldPath == path || file.NewPath == path).Select(file => file.NewPath).Distinct(StringComparer.Ordinal).ToArray();
                    var currentPath = candidates.Length == 1 && CodeText.SafePath(candidates[0]) ? candidates[0] : path;
                    var published = await Remote(currentPath, snapshot.HeadSha);
                    if (!localFiles.TryGetValue(currentPath, out var local))
                    {
                        var localHead = before.Head is null ? CodeText.Unknown(currentPath, "HEAD", "HEAD отсутствует.") : await CodeContextFiles.Tree(directory, currentPath, before.Head, deadline.Token);
                        var index = await CodeContextFiles.Index(directory, currentPath, deadline.Token);
                        local = (localHead, index, await CodeContextFiles.Working(directory, currentPath, localHead.State == "Ready" || index.State == "Ready", deadline.Token));
                        localFiles[currentPath] = local;
                    }
                    ReviewDiff? originalDiff = null;
                    if (oldSide)
                    {
                        var baseSha = String(position, "base_sha"); var startSha = String(position, "start_sha");
                        originalDiff = CodeText.Sha(baseSha) && CodeText.Sha(startSha)
                            ? await reader.ReviewDiffAsync(projectId, snapshot with { HeadSha = head }, discussion with { Notes = group.ToArray() }, deadline.Token, baseSha, startSha)
                            : new ReviewDiff("Unavailable", "Нет полного исходного head/base/start; другая версия Diff не подставляется.", null, null, null, null, []);
                        if (originalDiff.Files.Sum(file => file.Diff.Length) > 12000)
                            originalDiff = originalDiff with { State = "Limited", Warning = "Исходный Diff превышает лимит контекста. Текст patch не включён.", Files = [] };
                    }
                    var resultLine = oldSide ? null : line; var resultEnd = oldSide ? null : end;
                    async Task<CodeFileEvidence> Compare(CodeText current)
                    {
                        var result = CodeContextComparison.Compare(original, current, resultLine, resultEnd);
                        if (original.Text is null || current.Text is null || original.Hash == current.Hash) return result;
                        var key = original.Hash + ":" + current.Hash;
                        if (!differences.TryGetValue(key, out var difference))
                        { difference = await CodeContextDiff.Read(original.Normalized!, current.Normalized!, deadline.Token); differences[key] = difference; }
                        return result with { DifferenceState = difference.State, Difference = difference.Patch,
                            Warning = difference.State != "Ready" ? result.Warning + " Сравнение ограничено: полный Diff не включён." : result.Warning };
                    }
                    anchors.Add(new(group.Select(note => note.Id).ToArray(), oldSide ? "Old" : "New",
                        CodeContextComparison.Source(commented, line, end), CodeContextComparison.Source(original, resultLine, resultEnd),
                        await Compare(published), await Compare(local.Head), await Compare(local.Index), await Compare(local.Working), originalDiff));
                }
                async Task<CodeText> Remote(string path, string sha)
                {
                    var key = sha + ":" + path;
                    if (cache.TryGetValue(key, out var found)) return found;
                    var local = await CodeContextFiles.Tree(directory, path, sha, deadline.Token);
                    var value = local.State == "Unknown" ? await reader.CodeFileAsync(projectId, snapshot, path, sha, deadline.Token) : local;
                    cache[key] = value; return value;
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { anchors.Clear(); warning = "Проверка кода не завершилась вовремя. Частичный результат не выдан за полный."; }
            catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            { anchors.Clear(); warning = "Безопасность/полнота снимка кода не подтверждена: версия недоступна, файл меняется, нетекстовый или symlink. Чтение обсуждения доступно."; }
        }
        var result = new DiscussionCodeContext(discussion.Id, discussion.Version, ReviewIdentity.Binding(snapshot), before.Directory,
            revision, before.Token, DateTimeOffset.UtcNow, anchors, warning);
        if (await IsCurrentAsync(projectId, result, token) == false)
            return result with { Anchors = [], Warning = "Git или локальный файл изменился во время проверки. Версии не смешаны; повторите проверку." };
        return result;
    }

    public async Task<bool?> IsCurrentAsync(Guid projectId, DiscussionCodeContext context, CancellationToken token)
    {
        try
        {
            var current = await PluginGit.Observe(projects, summaries, projectId, context.Directory, token);
            var result = await IsCurrentAtAsync(context, current, new Dictionary<string, CodeText>(StringComparer.Ordinal), token);
            var after = await PluginGit.Observe(projects, summaries, projectId, context.Directory, token);
            if (after.Token != current.Token) return false;
            return result;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        { return null; }
    }
    // Worktree projection already owns a fresh Git observation. Share that and
    // read each referenced working file once, rather than N full Git inventories.
    internal async Task<bool?> IsCurrentAtAsync(DiscussionCodeContext context, GitObservation current, IDictionary<string, CodeText> files, CancellationToken token)
    {
        if (current.Token != context.WorktreeToken) return false;
        if (context.Anchors.Count == 0) return null;
        var uncertain = false;
        foreach (var anchor in context.Anchors.DistinctBy(anchor => anchor.Working.Path))
        {
            if (anchor.Working.ContentHash is null && anchor.Working.State != "Deleted") { uncertain = true; continue; }
            if (!files.TryGetValue(anchor.Working.Path, out var working))
            {
                working = await CodeContextFiles.Working(context.Directory, anchor.Working.Path,
                    anchor.LocalHead.ContentHash is not null || anchor.Index.ContentHash is not null, token);
                files[anchor.Working.Path] = working;
            }
            if (working.State == "Unknown") { uncertain = true; continue; }
            if (working.Hash != anchor.Working.ContentHash || (working.State == "Missing") != (anchor.Working.State == "Deleted")) return false;
        }
        return uncertain ? null : true;
    }
    private static string? String(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
    private static int? Line(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out var line) && line is > 0 and <= 1000000 ? line : null;
}
