using Common.Processes;
using ModuleContracts.Applications;

namespace TodoGraph.Api.Applications;

public sealed partial class TaskApplicationRuntime
{
    // Private lifecycle adapter, not another process abstraction/registry. Reuses the existing SDK handle.
    private sealed record ProcessView(bool Present, int? Pid, int[] ProcessIds, int? ExitCode, bool Stopped, string[] Output, string? Error = null);
    private sealed record Service(Guid Id, ApplicationServiceProfile Profile, string Directory, WindowsApplicationProcess? Process, string? Error,
        IManagedApplicationProcess? Managed = null)
    {
        private readonly object processGate = new();
        private volatile bool closed;
        private volatile bool stopping;
        private ProcessView? final;
        private ProcessView? lastRead;
        public bool HasHandle => !closed && (Managed is not null || Process is not null);
        public ProcessView Read()
        {
            // A slow cleanup of one plugin handle must not hold the entire runtime GET/gate.
            if (!Monitor.TryEnter(processGate))
                return (Volatile.Read(ref lastRead) ?? new(Managed is not null || Process is not null, null, [], null, stopping, [])) with { Stopped = stopping };
            try
            {
                if (closed) return final!;
                try
                {
                    ProcessView view;
                    if (Managed is { } handle)
                    {
                        var snapshot = handle.Read();
                        view = new(true, snapshot.Pid, snapshot.ProcessIds, snapshot.ExitCode, stopping || snapshot.State is "Stopped" or "Stopping", snapshot.Output);
                    }
                    else view = new(Process is not null, Process?.Pid, Process?.ProcessIds() ?? [], Process?.ExitCode, Process?.Stopped ?? false, Process?.Output ?? []);
                    Volatile.Write(ref lastRead, view); return view;
                }
                catch (Exception error) { return new(true, null, [], null, stopping, [], "Не удалось прочитать управляемый процесс: " + error.Message); }
            }
            finally { Monitor.Exit(processGate); }
        }
        public int[] ProcessIds() => Read().ProcessIds;
        public void Stop()
        {
            lock (processGate)
            {
                if (closed) return;
                stopping = true;
                if (Managed is { } handle) handle.Stop(); else Process?.Stop();
            }
        }
        public void Dispose()
        {
            lock (processGate)
            {
                if (closed) return;
                stopping = true;
                var snapshot = Read();
                if (Managed is { } handle) handle.Dispose(); else Process?.Dispose();
                final = snapshot with { ProcessIds = [], Stopped = true }; Volatile.Write(ref lastRead, final); closed = true;
            }
        }
    }
}
