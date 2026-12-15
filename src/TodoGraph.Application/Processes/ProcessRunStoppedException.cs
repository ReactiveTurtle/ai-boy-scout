namespace TodoGraph.Application.Processes;

/// <summary>A stale writer attempted to change a run after its stop request was persisted.</summary>
public sealed class ProcessRunStoppedException() : InvalidOperationException("The ProcessRun has been stopped by the user.");
