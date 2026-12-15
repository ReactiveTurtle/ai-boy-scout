using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using System.Text.Json.Nodes;
using System.Text.Json;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitChangesPlugin;

public sealed class RepositoryReviewService(RepositoryReviewDbContext db, IPluginProjectContext projects, IGitWorktreeReader git, IGitParentDiffReader parentGit, IGitReviewFileReader reviewFiles) : IRepositoryCommentReviews
{
    public async Task<RepositoryCommentDetail> AddAsync(Guid projectId, AddRepositoryComment request, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 8000 || request.ContextLines is < 3 or > 1_000_000 ||
            string.IsNullOrWhiteSpace(request.FileId) || request.FileId.Length > 32768 ||
            request.ExpectedVersion is not { Id: { Length: 67 } id, Kind: "ContentFingerprint" or "MetadataOnly" } ||
            !id.StartsWith("v1:", StringComparison.Ordinal) || !id[3..].All(Uri.IsHexDigit) ||
            request.Line is { } line && (line.Side is not ("Old" or "New") || line.Number <= 0 ||
                line.EndNumber is { } end && (end < line.Number || (long)end - line.Number >= 200)))
            throw new ArgumentException("Укажите RequestId, текст и точную версию/строку показанного файла.");
        var project = await DemandProject(projectId, token);
        if (request.Comparison is not ("Staged" or "Unstaged" or "Parent")) throw new ArgumentException("Выберите Staged, Unstaged или Parent.");
        request = request with { Directory = DirectoryAddress(request.Directory), Text = request.Text.Trim() };
        var payload = ReviewJson.Write(request);
        var saved = await db.RepositoryReviewComments.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == projectId && x.RequestId == request.RequestId, token);
        if (saved is not null) return Replay(saved);
        var snapshot = await reviewFiles.ReadAsync(project.FullPath, request.Directory, request.Comparison, request.FileId,
            request.ExpectedVersion, request.Line is null ? null : request.ContextLines, token);
        var file = snapshot.State == "Ready" ? snapshot.Files.SingleOrDefault(x => x.Id == request.FileId) : null;
        if (snapshot.Version is null || file?.Version != request.ExpectedVersion)
            throw new InvalidOperationException("Diff, файл или его версия изменились. Перечитайте Diff и заново выберите адрес замечания.");
        var target = new RepositoryReviewTarget(snapshot.CapturedAt, request.Comparison, snapshot.BaseRef!, snapshot.BaseCommit, snapshot.Version,
            file.Id, file.Path, file.OldPath, file.Status, file.Source, file.Kind, file.Message, file.Version!,
            request.Line is null ? null : ReviewLineValidator.Read(file, request.Line));
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        saved = await db.RepositoryReviewComments.SingleOrDefaultAsync(x => x.ProjectId == projectId && x.RequestId == request.RequestId, token);
        if (saved is not null) return Replay(saved);
        saved = new() { Id = Guid.NewGuid(), ProjectId = projectId, Scope = Scope(project.FullPath, request.Directory), RepositoryPath = project.FullPath,
            Directory = request.Directory, RequestId = request.RequestId, RequestJson = payload, Text = request.Text, TargetJson = ReviewJson.Write(target),
            Patch = file.Patch, CreatedAt = DateTimeOffset.UtcNow };
        db.RepositoryReviewComments.Add(saved); await db.SaveChangesAsync(token); await transaction.CommitAsync(token);
        return new(View(saved, null), saved.Patch);

        RepositoryCommentDetail Replay(RepositoryReviewCommentRecord row)
        {
            if (row.RequestJson != payload) throw new InvalidOperationException("RequestId уже использован для другого замечания. Повторите исходный запрос.");
            return new(View(row, null), row.Patch);
        }
    }

    public async Task<IReadOnlyList<RepositoryCommentFileSummary>> FilesAsync(Guid projectId, string directory, CancellationToken token)
    {
        var project = await DemandProject(projectId, token); var scope = Scope(project.FullPath, DirectoryAddress(directory));
        // Only paths/counts cross the wire. Do not eagerly transfer every historical quote to build a file filter.
        return await db.Database.SqlQuery<RepositoryCommentFileSummary>($"""
            SELECT json_extract("TargetJson", '$.path') AS "Path", COUNT(*) AS "TotalCount",
                   SUM(CASE WHEN "Resolved" = 0 THEN 1 ELSE 0 END) AS "OpenCount"
            FROM "repository_review_comments" WHERE "ProjectId" = {projectId} AND "Scope" = {scope}
            GROUP BY json_extract("TargetJson", '$.path') ORDER BY "Path"
            """).ToArrayAsync(token);
    }

    public async Task<RepositoryCommentFilePage> FileAsync(Guid projectId, string directory, string path, long? before, CancellationToken token)
    {
        if (before is <= 0 || string.IsNullOrWhiteSpace(path) || path.Length > 32768) throw new ArgumentException("Укажите путь файла и допустимый курсор.");
        var project = await DemandProject(projectId, token); var scope = Scope(project.FullPath, DirectoryAddress(directory));
        var query = db.RepositoryReviewComments.FromSqlInterpolated($"""
            SELECT * FROM "repository_review_comments" WHERE "ProjectId" = {projectId} AND "Scope" = {scope}
                AND json_extract("TargetJson", '$.path') = {path}
            """).AsNoTracking();
        // Keep nullable cursor evaluation outside EF's expression interpreter: its
        // process-wide field cache can otherwise retain this collectible closure.
        var page = query;
        if (before is { } cursor) page = page.Where(x => x.Sequence < cursor);
        var rows = await page.OrderByDescending(x => x.Sequence).Take(51)
            .Select(x => new RepositoryReviewCommentRecord { Id = x.Id, Sequence = x.Sequence, Text = x.Text, CreatedAt = x.CreatedAt, Resolved = x.Resolved,
                Revision = x.Revision, TargetJson = x.TargetJson }).ToArrayAsync(token);
        var ids = rows.Take(50).Select(x => x.Id).ToArray();
        var replies = await db.RepositoryReviewItems.AsNoTracking().Where(x => ids.Contains(x.CommentId))
            .GroupBy(x => x.CommentId).Select(group => group.OrderByDescending(x => x.Sequence).First()).ToArrayAsync(token);
        return new(rows.Take(50).Select(x => View(x, replies.FirstOrDefault(r => r.CommentId == x.Id) is { } reply ? Reply(reply) : null)).ToArray(),
            rows.Length > 50 ? rows[49].Sequence : null, await query.CountAsync(token));
    }

    public async Task<RepositoryReviewState> ReadAsync(Guid projectId, string directory, long? before, CancellationToken token)
    {
        if (before is <= 0) throw new ArgumentException("Недопустимый курсор.");
        var project = await DemandProject(projectId, token); var scope = Scope(project.FullPath, DirectoryAddress(directory));
        var query = db.RepositoryReviewComments.AsNoTracking().Where(x => x.ProjectId == projectId && x.Scope == scope);
        var page = query;
        if (before is { } cursor) page = page.Where(x => x.Sequence < cursor);
        var rows = await page.OrderByDescending(x => x.Sequence).Take(51)
            .Select(x => new RepositoryReviewCommentRecord { Id = x.Id, Sequence = x.Sequence, Text = x.Text, CreatedAt = x.CreatedAt, Resolved = x.Resolved,
                Revision = x.Revision, TargetJson = x.TargetJson }).ToArrayAsync(token);
        var ids = rows.Take(50).Select(x => x.Id).ToArray();
        var replies = await db.RepositoryReviewItems.AsNoTracking().Where(x => ids.Contains(x.CommentId))
            .GroupBy(x => x.CommentId).Select(group => group.OrderByDescending(x => x.Sequence).First()).ToArrayAsync(token);
        var active = await db.RepositoryReviewJobs.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == projectId && x.ActiveScope == scope, token);
        var latest = await db.RepositoryReviewJobs.AsNoTracking().Where(x => x.ProjectId == projectId && x.Scope == scope).OrderByDescending(x => x.Sequence).FirstOrDefaultAsync(token);
        return new(rows.Take(50).Select(x => View(x, replies.FirstOrDefault(r => r.CommentId == x.Id) is { } reply ? Reply(reply) : null)).ToArray(),
            rows.Length > 50 ? rows[49].Sequence : null, await query.CountAsync(x => !x.Resolved, token), await query.CountAsync(token),
            active is null ? null : await JobView(active, token), latest is null ? null : await JobView(latest, token));
    }

    public async Task<RepositoryCommentDetail?> DetailAsync(Guid projectId, Guid id, CancellationToken token)
    {
        await DemandProject(projectId, token);
        var row = await db.RepositoryReviewComments.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == projectId && x.Id == id, token);
        return row is null ? null : new(View(row, null), row.Patch);
    }

    public async Task<RepositoryReplyPage> RepliesAsync(Guid projectId, Guid id, long? before, CancellationToken token)
    {
        if (before is <= 0) throw new ArgumentException("Недопустимый курсор.");
        await DemandComment(projectId, id, token);
        var query = db.RepositoryReviewItems.AsNoTracking().Where(x => x.CommentId == id);
        if (before is { } cursor) query = query.Where(x => x.Sequence < cursor);
        var rows = await query.OrderByDescending(x => x.Sequence).Take(51).ToArrayAsync(token);
        return new(rows.Take(50).Select(Reply).ToArray(), rows.Length > 50 ? rows[49].Sequence : null);
    }

    public async Task<RepositoryDecisionReceipt> DecideAsync(Guid projectId, Guid id, DecideRepositoryComment request, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || request.ExpectedRevision < 0) throw new ArgumentException("Укажите RequestId и текущую revision замечания.");
        await DemandProject(projectId, token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var saved = await db.RepositoryReviewDecisions.SingleOrDefaultAsync(x => x.ProjectId == projectId && x.RequestId == request.RequestId, token);
        if (saved is not null)
        {
            if (saved.CommentId != id || saved.ExpectedRevision != request.ExpectedRevision || saved.Resolved != request.Resolved)
                throw new InvalidOperationException("RequestId решения уже использован с другими аргументами.");
            return new(id, request.RequestId, saved.Resolved, saved.Revision);
        }
        var row = await DemandComment(projectId, id, token);
        if (row.Revision != request.ExpectedRevision) throw new InvalidOperationException("Состояние замечания изменилось. Обновите список.");
        row.Resolved = request.Resolved; row.Revision++;
        db.RepositoryReviewDecisions.Add(new() { ProjectId = projectId, RequestId = request.RequestId, CommentId = id,
            ExpectedRevision = request.ExpectedRevision, Resolved = request.Resolved, Revision = row.Revision, CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(token); await transaction.CommitAsync(token);
        return new(id, request.RequestId, row.Resolved, row.Revision);
    }

    public Task<RepositoryReviewReceipt> StartAsync(Guid projectId, StartRepositoryReview request, CancellationToken token) =>
        StartSelectedAsync(projectId, request, null, null, null, token);

    public async Task<JsonObject> StartAsync(Guid projectId, Guid commentId, StartCommentReview request, CancellationToken token)
    {
        if (commentId == Guid.Empty || request.ExpectedRevision < 0) throw new ArgumentException("Укажите замечание и его текущую revision.");
        var comment = await DemandComment(projectId, commentId, token);
        if (request.ConversationJson is { } conversation && (Encoding.UTF8.GetByteCount(conversation) > 48 * 1024 || JsonNode.Parse(conversation) is not JsonArray))
            throw new ArgumentException("История обсуждения недоступна или превышает 48 КиБ; она не обрезана.");
        var receipt = await StartSelectedAsync(projectId, new(request.RequestId, comment.Directory, request.Model, request.Variant), commentId, request.ExpectedRevision, request.ConversationJson, token);
        return JsonSerializer.SerializeToNode(receipt, ReviewJson.Options)!.AsObject();
    }

    private async Task<RepositoryReviewReceipt> StartSelectedAsync(Guid projectId, StartRepositoryReview request, Guid? commentId, long? expectedRevision, string? conversationJson, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.Model) || request.Model.Length > 256 ||
            request.Model.IndexOf('/') is <= 0 || request.Model.EndsWith('/') || request.Variant?.Length > 128)
            throw new ArgumentException("Выберите модель ревью и укажите RequestId.");
        var project = await DemandProject(projectId, token);
        request = request with { Directory = DirectoryAddress(request.Directory), Model = request.Model.Trim(), Variant = string.IsNullOrWhiteSpace(request.Variant) ? null : request.Variant.Trim() };
        var payload = commentId is null ? ReviewJson.Write(request) : ReviewJson.Write(new SelectedReviewRequest(request, commentId, expectedRevision, conversationJson));
        var saved = await db.RepositoryReviewJobs.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == projectId && x.RequestId == request.RequestId, token);
        if (saved is not null) return await Replay(saved);
        var scope = Scope(project.FullPath, request.Directory);
        // Only consumers with Parent remarks pay for history detection. Capture outside the write transaction.
        var selected = db.RepositoryReviewComments.AsNoTracking().Where(x => x.ProjectId == projectId && x.Scope == scope && !x.Resolved);
        // As with cursors, don't pass a lifted nullable comparison to the interpreter.
        if (commentId is { } selectedId) selected = selected.Where(x => x.Id == selectedId);
        var targets = await selected.OrderBy(x => x.Sequence).Take(201).Select(x => x.TargetJson).ToArrayAsync(token);
        var parent = targets.Any(value => ReviewJson.Read<RepositoryReviewTarget>(value).Comparison == "Parent")
            ? await parentGit.ReadParentChangesAsync(project.FullPath, request.Directory, token) : null;
        // Captured input, not a lock on external Git/files. Even an unavailable current Diff is an explicit input limitation.
        var staged = await git.ReadChangesAsync(project.FullPath, request.Directory, "Staged", token);
        var unstaged = await git.ReadChangesAsync(project.FullPath, request.Directory, "Unstaged", token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        saved = await db.RepositoryReviewJobs.SingleOrDefaultAsync(x => x.ProjectId == projectId && x.RequestId == request.RequestId, token);
        if (saved is not null) return await Replay(saved);
        if (await db.RepositoryReviewJobs.AnyAsync(x => x.ProjectId == projectId && x.ActiveScope == scope, token))
            throw new InvalidOperationException("Обработка этого worktree уже выполняется. Новые замечания останутся для следующего запуска.");
        var comments = await selected.OrderBy(x => x.Sequence).Take(201).ToArrayAsync(token);
        if (comments.Length == 0) throw new InvalidOperationException("Открытых замечаний нет.");
        if (commentId is not null && (comments.Length != 1 || comments[0].Revision != expectedRevision))
            throw new InvalidOperationException("Замечание изменилось. Перечитайте его перед обработкой.");
        if (comments.Length > 200) throw new InvalidOperationException("Открытых замечаний больше 200. Пакет не отправлен: сначала сократите открытый список, замечания не были молча пропущены.");
        if (parent is null && comments.Any(comment => ReviewJson.Read<RepositoryReviewTarget>(comment.TargetJson).Comparison == "Parent"))
            throw new InvalidOperationException("Во время подготовки появились замечания Parent. Перечитайте список и повторите запуск: снимок Parent ещё не получен, обработка не запускалась.");
        saved = new() { Id = Guid.NewGuid(), ProjectId = projectId, RequestId = request.RequestId, RequestJson = payload, Scope = scope, ActiveScope = scope,
            Directory = request.Directory, Model = request.Model, Variant = request.Variant, CreatedAt = DateTimeOffset.UtcNow };
        db.RepositoryReviewJobs.Add(saved);
        foreach (var comment in comments)
        {
            var target = ReviewJson.Read<RepositoryReviewTarget>(comment.TargetJson);
            var current = target.Comparison switch
            {
                "Staged" => staged,
                "Unstaged" => unstaged,
                "Parent" => parent!,
                _ => new GitDiffSnapshot("UnknownComparison", "Вид исходного сравнения не поддержан; другой Diff не подставляется.", null, null, null, null, DateTimeOffset.UtcNow, [])
            };
            var file = current.State == "Ready" ? current.Files.SingleOrDefault(x => x.Path == target.Path) : null;
            var input = ReviewJson.Write(new ReviewInput(comment.Id, new(comment.Text, target, comment.Patch),
                new(current.Comparison, current.State, current.Message, current.Warning, current.CapturedAt, current.BaseRef, current.BaseCommit, file),
                file?.Version is { Kind: "ContentFingerprint" } version && target.FileVersion.Kind == "ContentFingerprint" && version == target.FileVersion
                    ? "ContentMatchesCapturedVersion" : "NotConfirmed", request.Directory));
            if (conversationJson is not null)
            {
                var value = JsonNode.Parse(input)!.AsObject(); value["conversation"] = JsonNode.Parse(conversationJson); input = value.ToJsonString(ReviewJson.Options);
            }
            var tooLarge = Encoding.UTF8.GetByteCount(input) > 64 * 1024;
            db.RepositoryReviewItems.Add(new() { Id = Guid.NewGuid(), JobId = saved.Id, CommentId = comment.Id, CommentRevision = comment.Revision,
                ContextJson = tooLarge ? "" : input, Status = tooLarge ? "Failed" : "Pending", Error = tooLarge ? "Контекст замечания больше 64 КиБ. Он не был обрезан или отправлен модели." : null });
        }
        await db.SaveChangesAsync(token); await transaction.CommitAsync(token);
        return await Receipt(saved, token);

        async Task<RepositoryReviewReceipt> Replay(RepositoryReviewJobRecord row)
        {
            if (row.RequestJson != payload) throw new InvalidOperationException("RequestId обработки уже использован с другими аргументами.");
            return await Receipt(row, token);
        }
    }

    public async Task<RepositoryReviewReceipt?> ReceiptAsync(Guid projectId, Guid requestId, CancellationToken token)
    {
        await DemandProject(projectId, token);
        var row = await db.RepositoryReviewJobs.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == projectId && x.RequestId == requestId, token);
        return row is null ? null : await Receipt(row, token);
    }
    public async Task<string> DirectoryAsync(Guid projectId, Guid commentId, CancellationToken token) => (await DemandComment(projectId, commentId, token)).Directory;
    public async Task<CommentReviewProposal> CaptureAsync(Guid projectId, Guid commentId, long expectedRevision, long replySequence, bool requireCurrentVersion, CancellationToken token)
    {
        var comment = await DemandComment(projectId, commentId, token);
        if (comment.Resolved || comment.Revision != expectedRevision) throw new InvalidOperationException("Замечание закрыто или изменилось. Перечитайте обсуждение.");
        var reply = await db.RepositoryReviewItems.AsNoTracking().Where(x => x.CommentId == commentId).OrderByDescending(x => x.Sequence).FirstOrDefaultAsync(token);
        if (reply is null || reply.Sequence != replySequence || reply.CommentRevision != expectedRevision || reply.Status is not ("Answered" or "NeedsClarification" or "Blocked") || string.IsNullOrWhiteSpace(reply.Reply))
            throw new InvalidOperationException("Ответ ИИ изменился или ещё не получен. Выберите актуальный ответ.");
        var context = JsonNode.Parse(reply.ContextJson) ?? throw new InvalidOperationException("Исходный контекст ответа недоступен.");
        var target = ReviewJson.Read<RepositoryReviewTarget>(comment.TargetJson);
        var captured = context["current"]?["file"];
        var version = captured?["version"]?.Deserialize<GitDiffVersion>(ReviewJson.Options);
        var fileId = captured?["id"]?.GetValue<string>();
        if (requireCurrentVersion && (version is not { Kind: "ContentFingerprint" } || fileId is null))
            throw new InvalidOperationException("Точная версия кода в ответе ИИ недоступна. Выполните новый разбор.");
        if (requireCurrentVersion)
        {
            var current = target.Comparison == "Parent" ? await parentGit.ReadParentChangesAsync(comment.RepositoryPath, comment.Directory, token)
                : await git.ReadChangesAsync(comment.RepositoryPath, comment.Directory, target.Comparison, token);
            if (current.State != "Ready" || current.Files.SingleOrDefault(x => x.Id == fileId)?.Version != version)
                throw new InvalidOperationException("Код изменился после ответа ИИ. Сначала повторите разбор; старое предложение не запущено.");
        }
        return new(comment.Id, comment.Revision, reply.Sequence, comment.Directory, reply.ContextJson, reply.Reply, target.Comparison, fileId, version);
    }
    private async Task<RepositoryReviewReceipt> Receipt(RepositoryReviewJobRecord row, CancellationToken token) =>
        new(row.Id, row.RequestId, await db.RepositoryReviewItems.AsNoTracking().Where(x => x.JobId == row.Id).OrderBy(x => x.Sequence).Select(x => x.CommentId).ToArrayAsync(token), row.CreatedAt);
    private async Task<RepositoryReviewJobView> JobView(RepositoryReviewJobRecord row, CancellationToken token)
    {
        var statuses = await db.RepositoryReviewItems.AsNoTracking().Where(x => x.JobId == row.Id).Select(x => x.Status).ToArrayAsync(token);
        return new(row.Id, row.Status, row.Model, row.CreatedAt, row.CompletedAt, statuses.Length,
            statuses.Count(x => x is "Answered" or "NeedsClarification" or "Blocked" or "Failed"), statuses.Count(x => x == "Failed"),
            statuses.Count(x => x is "Blocked" or "NeedsClarification" || x is not ("Pending" or "CreatingChat" or "Awaiting" or "Answered" or "Failed")));
    }
    private async Task<ReviewProject> DemandProject(Guid projectId, CancellationToken token) =>
        new(await projects.RepositoryAsync(projectId, token));
    private async Task<RepositoryReviewCommentRecord> DemandComment(Guid projectId, Guid id, CancellationToken token)
    {
        await DemandProject(projectId, token);
        return await db.RepositoryReviewComments.SingleOrDefaultAsync(x => x.ProjectId == projectId && x.Id == id, token) ?? throw new KeyNotFoundException();
    }
    private static string DirectoryAddress(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 || !Path.IsPathFullyQualified(value)) throw new ArgumentException("Укажите абсолютный адрес worktree.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
    }
    private static string Scope(string repository, string directory)
    {
        var value = DirectoryAddress(repository) + '\0' + directory;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? value.ToUpperInvariant() : value)));
    }
    private static RepositoryCommentView View(RepositoryReviewCommentRecord row, RepositoryCommentReply? reply) =>
        new(row.Id, row.Text, row.CreatedAt, row.Resolved, row.Revision, ReviewJson.Read<RepositoryReviewTarget>(row.TargetJson), reply);
    internal static RepositoryCommentReply Reply(RepositoryReviewItemRecord row) => new(row.Sequence, row.JobId, row.CommentId, row.Status, row.Reply, row.Error, row.ChatId, row.CompletedAt);
}
internal sealed record ReviewProject(string FullPath);
internal sealed record SelectedReviewRequest(StartRepositoryReview Request, Guid? CommentId, long? ExpectedRevision, string? ConversationJson);
internal sealed record ReviewOriginal(string Text, RepositoryReviewTarget Target, string? Patch);
internal sealed record ReviewCurrent(string? Comparison, string State, string? Message, string? Warning, DateTimeOffset CapturedAt, string? BaseRef, string? BaseCommit, GitDiffFile? File);
internal sealed record ReviewInput(Guid CommentId, ReviewOriginal Original, ReviewCurrent Current, string Applicability, string WorktreeAddress);
