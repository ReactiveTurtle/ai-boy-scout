namespace ModuleContracts.Applications;

public sealed record ApplicationProcessSnapshot(Guid InstanceId, Guid ProjectId, Guid OwnerId, string WorktreePath,
    int Pid, int[] ProcessIds, int? ExitCode, string State, ApplicationProcessPort[] Ports, string[] Output);
