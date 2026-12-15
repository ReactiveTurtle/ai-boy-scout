namespace TodoGraph.GitLabCommentsPlugin;

public static class DiscussionStatuses
{
    public static bool Valid(string state) => state is "New" or "Selected" or "NeedsFix" or "NeedsResponse" or "Reviewed" or "Done" or "Ignored";
    // Called inside the same subscription lease as result persistence. Never replay
    // status side effects for older contracts, completed jobs or changed human marks.
    public static Subscription Complete(Subscription current, ReviewJob completed, bool contextCurrent)
    {
        var original = ReviewService.Find(current, completed.Id);
        if (original.Phase == "Finished") return current;
        var reason = completed.Recommendation;
        if (completed.ContractVersion < 4 || reason is null) return ReviewService.Replace(current, completed);
        var mark = current.Marks.GetValueOrDefault(completed.Request.DiscussionId);
        var application = !ReviewIdentity.Current(current, completed.Request) || !contextCurrent ? "Stale"
            : mark != completed.BaselineMark || mark is { Source: "Human", State: "Done" } && mark.Version == completed.Request.ExpectedVersion && mark.Binding == completed.Request.ExpectedBinding ? "HumanOrNewerMarkPreserved"
            : (current.Reviews ?? []).LastOrDefault(job => job.Request.DiscussionId == completed.Request.DiscussionId)?.Id != completed.Id ? "NewerReviewPreserved"
            : "Applied";
        var result = ReviewService.Replace(current, completed with { MarkApplication = application });
        if (application != "Applied") return result;
        var state = reason.Action == "Fix" ? "NeedsFix" : "New";
        return result with { Marks = new Dictionary<string, LocalMark>(current.Marks, StringComparer.Ordinal) {
            [completed.Request.DiscussionId] = new(state, completed.Request.ExpectedVersion, DateTimeOffset.UtcNow, "AI", reason.Reason,
                completed.Id, completed.Request.ExpectedBinding, Guid.NewGuid().ToString("N")) } };
    }
    public static string Revision(LocalMark? mark) => mark?.Revision ?? (mark is null ? "none" : TodoGraph.PluginSupport.PluginGit.Digest(System.Text.Json.JsonSerializer.Serialize(mark, CommentsJson.General)));
}
