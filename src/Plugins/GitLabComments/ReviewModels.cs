using System.Text.Json;
using System.Text.Json.Serialization;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReviewRequest(Guid RequestId, string DiscussionId, string ExpectedVersion, string ExpectedBinding, string Model, string? Variant,
    string? Directory = null, string? ExpectedWorktreeRevision = null, Guid? ParentReviewId = null, string? Text = null);
public sealed record ReviewDiffFile(string OldPath, string NewPath, string Diff, bool NewFile, bool DeletedFile, bool RenamedFile,
    bool Collapsed, bool TooLarge);
public sealed record ReviewDiff(string State, string? Warning, long? VersionId, string? HeadSha, string? BaseSha, string? StartSha,
    IReadOnlyList<ReviewDiffFile> Files);
public sealed record ReviewJob(Guid Id, ReviewRequest Request, string Directory, string Context, int ContractVersion,
    string Phase, string Status, Guid? ChatId, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt,
    string ContextState, string? ContextWarning, string? Reply = null, string? Error = null,
    DiscussionCodeContext? CodeContext = null, LocalMark? BaselineMark = null, ReviewRecommendation? Recommendation = null, string? MarkApplication = null)
{
    public ReviewResearchWait? ResearchWait { get; init; }
}
public sealed record ReviewResearchWait(string Reason, string State, long? RequestId = null, string? DeliveryError = null);
public sealed record ReviewJobView(Guid Id, string DiscussionId, string Version, string Binding, string Model, string? Variant,
    string Status, Guid? ChatId, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt,
    string ContextState, string? ContextWarning, string? Reply, string? Error, bool IsCurrent,
    Guid? ParentReviewId = null, string? Text = null, CodeContextView? CodeContext = null,
    ReviewRecommendation? Recommendation = null, string? MarkApplication = null, string? Phase = null)
{
    public ReviewResearchWait? ResearchWait { get; init; }
}
public sealed record ReviewRecommendation(string Action, string Reason, string? ReplyDraft, string? Relevance = null);
public sealed record ReviewAnswer(Guid RequestId, string DiscussionId, string Version, string Binding, string Outcome, string Reply,
    ReviewRecommendation? Recommendation = null);

public static class ReviewIdentity
{
    public static string Binding(ReviewSnapshot snapshot) => PluginGit.Digest(JsonSerializer.Serialize(new BindingFingerprint(
        snapshot.Url, snapshot.ProjectId, snapshot.Iid, snapshot.SourceBranch, snapshot.TargetBranch, snapshot.HeadSha, snapshot.State), CommentsJson.General));
    public static bool Current(Subscription subscription, ReviewRequest request) => subscription.History.LastOrDefault() is { } snapshot &&
        Binding(snapshot) == request.ExpectedBinding && snapshot.Discussions.Any(item => item.Id == request.DiscussionId && item.Version == request.ExpectedVersion);
    public static bool Active(ReviewJob job) => job.Status is "Queued" or "Running" or "Unknown";
    public static ReviewJobView View(Subscription subscription, ReviewJob job) => new(job.Id, job.Request.DiscussionId,
        job.Request.ExpectedVersion, job.Request.ExpectedBinding, job.Request.Model, job.Request.Variant, job.Status, job.ChatId,
        job.CreatedAt, job.CompletedAt, job.ContextState, job.ContextWarning, job.Reply, job.Error, Current(subscription, job.Request), job.Request.ParentReviewId, job.Request.Text,
        job.CodeContext is null ? null : new(job.CodeContext, null, "Снимок контекста на момент запуска; локальная актуальность сейчас не подтверждена."), job.Recommendation, job.MarkApplication, job.Phase) { ResearchWait = job.ResearchWait };
    public static void Validate(ReviewRequest request)
    {
        if (request.ParentReviewId == Guid.Empty || request.ParentReviewId is null && request.Text is not null ||
            request.ParentReviewId is not null && (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 8000 || request.Text.Contains('\0')))
            throw new ArgumentException("Для уточнения нужны точный исходный анализ и текст от 1 до 8000 символов.");
        if (request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.DiscussionId) || request.DiscussionId.Length > 200 ||
            string.IsNullOrWhiteSpace(request.ExpectedVersion) || request.ExpectedVersion.Length != 64 ||
            string.IsNullOrWhiteSpace(request.ExpectedBinding) || request.ExpectedBinding.Length != 64)
            throw new ArgumentException("Нужны RequestId и точная редакция обсуждения/MR.");
        var slash = request.Model?.IndexOf('/') ?? -1;
        if (string.IsNullOrWhiteSpace(request.Model) || slash < 1 || slash == request.Model.Length - 1 || request.Model.Length > 250 ||
            request.Model != request.Model.Trim() || request.Model.Any(char.IsControl) || request.Variant?.Length > 100 || request.Variant?.Any(char.IsControl) == true)
            throw new ArgumentException("Выберите точную модель и режим из каталога. Автоматической подмены нет.");
    }
}
