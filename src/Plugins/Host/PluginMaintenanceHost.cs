using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TodoGraph.Plugins.Host;

// AppHost integration, deliberately absent from ModuleContracts and plugin DI capabilities.
public static class PluginMaintenanceHost
{
    public static void AddPluginMaintenance(this PluginCatalog catalog, IServiceCollection services, string? verificationWrapper)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(verificationWrapper)) return;
        if (!Path.IsPathFullyQualified(verificationWrapper) || Path.GetFileName(verificationWrapper) != "invoke-verify.ps1")
            throw new InvalidOperationException("Plugin maintenance requires the authoritative absolute Recovery:VerificationWrapper, not a client lock directory.");
        PluginCatalog.DemandPlain(verificationWrapper);
        if (!File.Exists(verificationWrapper)) throw new FileNotFoundException("Workspace verification wrapper is missing.", verificationWrapper);
        var scripts = Path.GetDirectoryName(verificationWrapper)!; var workspace = Path.GetDirectoryName(scripts)!;
        if (!File.Exists(Path.Combine(scripts, "workspace-lock.ps1"))) throw new FileNotFoundException("Compatible workspace FIFO protocol is missing.");
        var artifacts = Path.Combine(workspace, "artifacts"); PluginCatalog.DemandPlain(artifacts);
        services.AddSingleton(provider => new PluginMaintenanceController(catalog, provider.GetRequiredService<IsolatedPluginRuntime>(), provider.GetRequiredService<IHostApplicationLifetime>(), artifacts));
        services.AddSingleton(new PluginMaintenancePipeAddress(PluginMaintenanceProtocol.PipeName(catalog.PackageDirectory)));
        services.AddHostedService<PluginMaintenanceServer>();
    }
}

internal sealed record PluginMaintenancePipeAddress(string Name);

internal sealed class PluginMaintenanceServer(PluginMaintenancePipeAddress address, PluginMaintenanceController controller,
    ILogger<PluginMaintenanceServer> logger) : BackgroundService
{
    private NamedPipeServerStream[] initial = [];
    private NamedPipeServerStream Create(bool first = false) => new(address.Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None));

    public override Task StartAsync(CancellationToken token)
    {
        try
        {
            initial = new NamedPipeServerStream[4];
            for (var index = 0; index < initial.Length; index++) initial[index] = Create(first: index == 0);
            return base.StartAsync(token);
        }
        catch { foreach (var pipe in initial) pipe?.Dispose(); throw; }
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.WhenAll(initial.Select(pipe => ListenAsync(pipe, stoppingToken))); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
    private async Task ListenAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(stoppingToken);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken); timeout.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    DemandLocalPeer(pipe);
                    var request = await PluginMaintenanceProtocol.ReadAsync<PluginMaintenanceRequest>(pipe, timeout.Token);
                    PluginMaintenanceReply reply;
                    try { reply = controller.Dispatch(request); }
                    catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or System.Text.Json.JsonException)
                    { reply = new("Rejected", request.Catalog, Environment.ProcessId, error.Message.Length > 3000 ? error.Message[..3000] : error.Message, request.PluginId, request.OperationId); }
                    await PluginMaintenanceProtocol.WriteAsync(pipe, reply, timeout.Token);
                }
                catch (Exception error) when (error is IOException or OperationCanceledException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    // A lost reply does not cancel the controller's tracked operation or release its locks.
                    if (!stoppingToken.IsCancellationRequested) logger.LogDebug("Maintenance client frame ended: {Message}", error.Message);
                }
                stoppingToken.ThrowIfCancellationRequested();
                var replacement = Create(); // Keep an instance alive while replacing the accepted stream.
                pipe.Dispose(); pipe = replacement;
            }
        }
        finally { pipe.Dispose(); }
    }
    public override async Task StopAsync(CancellationToken token)
    {
        await base.StopAsync(token);
        await controller.DrainAsync(token); // Operations observe host ApplicationStopping, never the connection token.
    }
    private static void DemandLocalPeer(NamedPipeServerStream pipe)
    {
        // CurrentUserOnly authenticates account/elevation, not the machine. Do not trust a host name in the JSON request.
        var name = new StringBuilder(256);
        var nameReturned = GetNamedPipeClientComputerName(pipe.SafePipeHandle, name, (uint)name.Capacity);
        var error = Marshal.GetLastWin32Error();
        // ERROR_PIPE_LOCAL (229) is Windows' explicit local-pipe result, NOT a generic failure fallback.
        // A returned computer name represents a remote peer; matching/spoofed names never grant access.
        if (!IsConfirmedLocalPipe(nameReturned, error))
            throw new UnauthorizedAccessException($"Only a confirmed local pipe may use plugin maintenance; nameReturned={nameReturned}, Win32={error}. Unknown results are denied.");
    }
    internal static bool IsConfirmedLocalPipe(bool nameReturned, int error) => !nameReturned && error == 229;
    [DllImport("kernel32.dll", EntryPoint = "GetNamedPipeClientComputerNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientComputerName(SafePipeHandle pipe, StringBuilder name, uint length);
}
