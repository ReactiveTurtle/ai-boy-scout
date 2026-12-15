namespace ModuleContracts.Applications;

public sealed record ApplicationProcessPort(int Port, string State, ApplicationProcessPortOwner[] Owners);
