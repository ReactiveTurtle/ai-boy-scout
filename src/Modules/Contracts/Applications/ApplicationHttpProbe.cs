namespace ModuleContracts.Applications;

/// <summary>A bounded unauthenticated loopback GET on a port declared by the same process request.</summary>
public sealed record ApplicationHttpProbe(int Port, string Path, int ExpectedStatus, int TimeoutSeconds);
