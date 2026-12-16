namespace TodoGraph.TasksPlugin;

// Jira worktree operations retain a native project address, not a project-owned Jira list.
internal sealed class JiraRegistry(TaskStore store)
{
    internal bool Global => store.HasBoard;
    internal T ReadGlobal<T>(Func<ProjectState, T> action) => store.Read(null, action);
    internal T Read<T>(Guid project, Func<ProjectState, T> action) => store.ReadBoard(project, action);
    internal T Change<T>(Guid project, Func<ProjectState, (ProjectState State, T Result)> action) => store.ChangeBoard(project, action);
    internal void DemandRequest(Guid project, Guid request) => Read(project, state =>
    {
        var owner = state.Receipts.SingleOrDefault(row => row.RequestId == request)?.NativeProjectId ?? state.Creations?.SingleOrDefault(row => row.RequestId == request)?.ProjectId ?? state.Searches?.SingleOrDefault(row => row.RequestId == request)?.ProjectId ?? state.MrRecoveries?.SingleOrDefault(row => row.RequestId == request)?.ProjectId;
        if (owner is { } id && id != project) throw new UnauthorizedAccessException("Исходное действие относится к другому проекту.");
        return true;
    });
}
