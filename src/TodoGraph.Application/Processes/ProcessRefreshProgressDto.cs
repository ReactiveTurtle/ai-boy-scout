namespace TodoGraph.Application.Processes;

public sealed record ProcessRefreshPartProgressDto(string Key, string Phase, int Round, string? SessionId, bool Completed, bool Active);

public sealed record ProcessRefreshProgressDto(string Phase, int Round, bool TotalsFinal, bool MainSessionCreated,
    IReadOnlyList<ProcessRefreshPartProgressDto> Parts)
{
    public int PlannedSubagents => Parts.Count;
    public int CompletedSubagents => Parts.Count(part => part.Completed);
    public int ActiveSubagents => Parts.Count(part => part.Active && !part.Completed);
    public int PlannedSessions => PlannedSubagents + 1;
    public int CreatedSessions => (MainSessionCreated ? 1 : 0) + Parts.Where(part => part.SessionId is not null).Select(part => part.SessionId).Distinct().Count();
    public int PhaseTotal => Parts.Count(part => part.Phase == Phase && part.Round == Round);
    public int PhaseCompleted => Parts.Count(part => part.Phase == Phase && part.Round == Round && part.Completed);
}
