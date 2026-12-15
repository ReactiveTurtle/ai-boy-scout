namespace TodoGraph.Domain.Processes;

public enum ProcessRunLogEntryKind
{
    StageConclusion,
    RepeatReason,
    UserComment,
    GitLabComment,
    UserPromptReformulationRequested,
    ProcessStopRequested,
    ProcessStopped,
    StageAssessment,
    StageResultRequested,
    StageModelChanged,
    ProcessResumed,
    ProcessRefreshed,
    StageAutoContinuationRequested,
    StageAutoResultRequested,
    TaskSupplementRecorded = 15,
    TaskSupplementApplied,
    ArtifactPublished = 19,
    ManualRouteRequested,
    ManualRouteAuthorized,
    ManualRouteSelected,
    StageArrived,
    StageAfterRequested,
    StageAfterCompleted,
}
