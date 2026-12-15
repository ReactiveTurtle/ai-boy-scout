using System.Text.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

/// <summary>Fixed read operations; never accepts a command, URL, worktree or ref name from the model.</summary>
public sealed class ReviewResearchTools(GitLabReader reader)
{
    private static readonly JsonSerializerOptions Json = CommentsJson.Options;
    public IReadOnlyList<ReadOnlyChatTool> Create(Guid projectId, ReviewJob job, Func<CancellationToken, Task> guard)
    {
        using var context = JsonDocument.Parse(job.Context);
        var mr = context.RootElement.GetProperty("mergeRequest");
        var snapshot = new ReviewSnapshot(mr.GetProperty("url").GetString()!, mr.GetProperty("projectId").GetInt64(), mr.GetProperty("iid").GetInt64(),
            mr.GetProperty("title").GetString()!, mr.GetProperty("state").GetString()!, mr.GetProperty("sourceBranch").GetString()!, mr.GetProperty("targetBranch").GetString()!,
            mr.GetProperty("headSha").GetString()!, context.RootElement.GetProperty("capturedAt").GetDateTimeOffset(), []);
        var head = context.RootElement.GetProperty("researchHead").GetString()!;
        var fileLists = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (!CodeText.Sha(head) || !CodeText.Sha(snapshot.HeadSha)) throw new ReviewGuardException("Нет закреплённого HEAD для исследования.");
        return [new("repository", """
            Research this discussion yourself BEFORE asking the human for code or Git evidence. Read-only, no shell.
            operation: files lists tracked paths containing path; search scans a page of files for literal query;
            read returns a text page of an exact relative file; history lists commits/renames (optional literal pickaxe query);
            diff shows a commit patch, or HEAD-to-index/working changes. All five arguments are required; use empty path/query and offset=0 when unused.
            revision: published (PINNED MR), head (PINNED local HEAD), index, working, or a full ancestor commit SHA from history.
            files/search path is a literal path substring, not a glob; empty means all tracked files. read/history/diff path is exact, relative, no .git/traversal/symlinks.
            Follow nextOffset until null before claiming an exhaustive search. Missing/skipped/limited data is NOT absence.
            read offset is characters; other offsets are file/commit indices. Responses identify revision/hash/time; distinguish published/local.
            Inspect replacement declarations/usages after a deletion or rename. Do not demand runtime tests for an obsolete code-structure question.
            If an object is absent locally, published files/read/search use configured GitLab GET, never fetch. No arbitrary URLs, ref names or other projects.
            """, JsonNode.Parse("""
            {"type":"object","properties":{"operation":{"type":"string","enum":["files","search","read","history","diff"]},"revision":{"type":"string"},"path":{"type":"string"},"query":{"type":"string","maxLength":200},"offset":{"type":"integer","minimum":0}},"required":["operation","revision","path","query","offset"],"additionalProperties":false}
            """)!.AsObject(), Call)];

        async Task<string> Call(JsonObject args, CancellationToken token)
        {
            await guard(token);
            if (args.Count != 5 || args.Any(p => p.Key is not ("operation" or "revision" or "path" or "query" or "offset"))) throw new ArgumentException("Нужны только operation/revision/path/query/offset.");
            string Text(string field) => args[field] is JsonValue value && value.TryGetValue<string>(out var text) ? text : throw new ArgumentException("Нужна строка " + field);
            var op = Text("operation"); var side = Text("revision"); var path = Text("path"); var query = Text("query");
            if (args["offset"] is not JsonValue number || !number.TryGetValue<int>(out var offset)) throw new ArgumentException("Нужен целый offset.");
            if (offset is < 0 or > 1000000 || path.Length > 4096 || query.Length > 200 || query.Any(char.IsControl) || path.Any(char.IsControl) ||
                path.Length > 0 && !CodeText.SafePath(op is "files" or "search" ? path.TrimEnd('/') : path)) throw new ArgumentException("Недопустимый путь/query/offset.");
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token); budget.CancelAfter(TimeSpan.FromSeconds(30)); token = budget.Token;
            PluginGit.DemandPlain(job.Directory);
            if (await PluginGit.Required(job.Directory, ["rev-parse", "--verify", "HEAD"], token) != head) throw new ReviewGuardException("HEAD worktree изменился; версии не смешаны. Запустите новый анализ текущей редакции.");
            var revision = side switch { "published" => snapshot.HeadSha, "head" or "index" or "working" => head, _ => side };
            if (!CodeText.Sha(revision)) throw new ArgumentException("Нужна сторона published/head/index/working или полный SHA из истории.");
            if (side is not ("published" or "head" or "index" or "working"))
            {
                var ancestor = await Git(["merge-base", "--is-ancestor", revision, head]);
                if (ancestor.Code != 0 && (await Git(["merge-base", "--is-ancestor", revision, snapshot.HeadSha])).Code != 0)
                    throw new UnauthorizedAccessException("Commit не принадлежит закреплённой истории этого worktree/MR.");
            }
            JsonObject result;
            switch (op)
            {
                case "files": case "search":
                    if (op == "search" && string.IsNullOrWhiteSpace(query)) throw new ArgumentException("Нужен literal query.");
                    var names = await Files(); var filtered = names.Where(name => name.Contains(path, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).ToArray();
                    var count = op == "files" ? 100 : 40; var page = filtered.Skip(offset).Take(count).ToArray();
                    int? next = offset + page.Length < filtered.Length ? offset + page.Length : null;
                    if (op == "files") result = new JsonObject { ["files"] = new JsonArray(page.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray()), ["nextOffset"] = next, ["total"] = filtered.Length };
                    else
                    {
                        var matches = new JsonArray(); var skipped = new JsonArray();
                        foreach (var name in page)
                        {
                            var file = await Read(name);
                            if (file.Text is null) { skipped.Add(new JsonObject { ["path"] = name, ["state"] = file.State, ["warning"] = file.Warning }); continue; }
                            var lines = file.Normalized!.Split('\n'); var hits = lines.Select((text, i) => new { line = i + 1, text }).Where(line => line.text.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
                            if (hits.Length > 0) matches.Add(new JsonObject { ["path"] = name, ["hash"] = file.Hash,
                                ["lines"] = new JsonArray(hits.Take(20).Select(line => (JsonNode)new JsonObject { ["line"] = line.line, ["text"] = line.text[..Math.Min(1000, line.text.Length)] }).ToArray()),
                                ["limited"] = hits.Length > 20 || hits.Any(line => line.text.Length > 1000) });
                        }
                        result = new JsonObject { ["matches"] = matches, ["skipped"] = skipped, ["nextOffset"] = next, ["scanned"] = page.Length, ["total"] = filtered.Length };
                    }
                    break;
                case "read":
                    if (!CodeText.SafePath(path)) throw new ArgumentException("Нужен точный относительный путь.");
                    var text = await Read(path); var content = text.Text;
                    result = new JsonObject { ["state"] = text.State, ["warning"] = text.Warning, ["path"] = path, ["hash"] = text.Hash, ["offset"] = offset,
                        ["text"] = content is null ? null : content.Substring(Math.Min(offset, content.Length), Math.Min(12000, Math.Max(0, content.Length - offset))),
                        ["nextOffset"] = content is not null && offset + 12000 < content.Length ? (int?)(offset + 12000) : null };
                    break;
                case "history":
                    var arguments = new List<string> { "log", "--max-count=20", "--skip=" + offset, "--format=%H %P %s", "--name-status", "--find-renames", "--no-ext-diff", "--no-textconv" };
                    if (query.Length > 0) arguments.Add("-S" + query);
                    if (path.Length > 0) arguments.Add("--follow");
                    arguments.Add(revision); arguments.Add("--"); if (path.Length > 0) arguments.Add(path);
                    var history = await Git(arguments.ToArray()); Demand(history);
                    result = new JsonObject { ["text"] = history.Output, ["nextOffset"] = history.Output.Length > 0 ? (int?)(offset + 20) : null };
                    break;
                case "diff":
                    var diff = side is "working" or "index"
                        ? await Git(["diff", "--no-ext-diff", "--no-textconv", "--find-renames", .. side == "index" ? new[] { "--cached" } : [], head, "--", .. path.Length == 0 ? Array.Empty<string>() : [path]])
                        : await Git(["show", "--format=fuller", "--no-ext-diff", "--no-textconv", "--find-renames", revision, "--", .. path.Length == 0 ? Array.Empty<string>() : [path]]);
                    Demand(diff); result = new JsonObject { ["text"] = diff.Output }; break;
                default: throw new ArgumentException("Неизвестная read-only операция.");
            }
            await guard(token);
            return new JsonObject { ["side"] = side, ["revision"] = side is "index" or "working" ? side : revision,
                ["pinnedHead"] = head, ["observedAt"] = DateTimeOffset.UtcNow, ["result"] = result }.ToJsonString(Json);

            Task<GitResult> Git(string[] arguments) => PluginGit.Run(job.Directory, ["--no-lazy-fetch", "--no-replace-objects", .. arguments], token);
            static void Demand(GitResult value) { if (value.Code != 0) throw new InvalidOperationException("Закреплённые Git-данные недоступны; fetch/подстановка версии не выполнялись."); }
            async Task<string[]> Files()
            {
                if (side is not ("index" or "working") && fileLists.TryGetValue(revision, out var cached)) return cached;
                var list = await Git(side is "index" or "working" ? ["ls-files", "-z"] : ["ls-tree", "-r", "--name-only", "-z", revision]);
                if (list.Code != 0 && side == "published") return fileLists[revision] = await reader.ResearchFilesAsync(projectId, snapshot, token);
                Demand(list); var files = list.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(CodeText.SafePath).Distinct(StringComparer.Ordinal).ToArray();
                if (side is not ("index" or "working")) fileLists[revision] = files;
                return files;
            }
            async Task<CodeText> Read(string name)
            {
                if (side == "working")
                {
                    var index = await CodeContextFiles.Index(job.Directory, name, token);
                    return await CodeContextFiles.Working(job.Directory, name, index.State == "Ready", token);
                }
                if (side == "index") return await CodeContextFiles.Index(job.Directory, name, token);
                var file = await CodeContextFiles.Tree(job.Directory, name, revision, token);
                return file.State == "Unknown" && side == "published" ? await reader.CodeFileAsync(projectId, snapshot, name, revision, token) : file;
            }
        }
    }
}
