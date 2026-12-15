namespace TodoGraph.Api.Applications;

// Preserve the existing API projection; native TCP enumeration has one shared implementation.
public static class WindowsTcpListeners
{
    public static Dictionary<int, ApplicationPortOwner[]> Read(IEnumerable<int> ports) =>
        Common.Processes.TcpListenerReader.Read(ports).ToDictionary(pair => pair.Key,
            pair => pair.Value.Select(owner => new ApplicationPortOwner(owner.Pid, owner.Name)).ToArray());
}
