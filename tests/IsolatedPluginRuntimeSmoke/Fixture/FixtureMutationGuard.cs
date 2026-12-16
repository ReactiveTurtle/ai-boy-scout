using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;

namespace IsolatedRuntimeFixture;

public sealed class FixtureMutationGuard(IConfiguration configuration) : IPluginWorktreeMutationGuard, IAsyncDisposable
{
    private WorktreeMutationContext? request;
    private string? instruction;
    private static string Mode => typeof(LocalState).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleOrDefault(item => item.Key == "MutationGuardExport")?.Value ?? "";
    internal static void Configure(IServiceCollection services)
    {
        if (Mode is "" or "missing") return;
        if (Mode == "keyed") services.AddKeyedScoped<IPluginWorktreeMutationGuard, FixtureMutationGuard>("unsupported");
        else if (Mode == "singleton") services.AddSingleton<IPluginWorktreeMutationGuard, FixtureMutationGuard>();
        else
        {
            services.AddScoped<IPluginWorktreeMutationGuard, FixtureMutationGuard>();
            if (Mode == "duplicate") services.AddScoped<IPluginWorktreeMutationGuard, FixtureMutationGuard>();
        }
    }
    public string PluginId => Mode == "wrong-id" ? "foreign-owner" : LocalState.PluginId;
    public string Contract => Mode == "wrong-contract" ? "unknown" : "worktree-mutation-guard-v1";
    public async Task<IAsyncDisposable> EnterAsync(WorktreeMutationContext context, CancellationToken token)
    {
        request = context;
        var path = Path.Combine(configuration["Fixture:MutationMarkers"] ?? context.Directory, context.RequestId.ToString("N"));
        instruction = await File.ReadAllTextAsync(path + ".mode", token);
        await File.WriteAllTextAsync(path + ".entered", "own private guard|" + LocalState.Version, token);
        if (instruction == "hold-enter")
            while (!File.Exists(path + ".release")) await Task.Delay(20, token);
        if (instruction == "throw-enter") throw new FixtureGuardException("Owned mutation acquisition failure");
        if (instruction == "null") return null!;
        return new FixtureMutationLease(path, instruction);
    }
    public async ValueTask DisposeAsync()
    {
        if (request is not null)
        {
            var path = Path.Combine(configuration["Fixture:MutationMarkers"] ?? request.Directory, request.RequestId.ToString("N"));
            await File.WriteAllTextAsync(path + ".scope-disposed", "own private scope");
            if (instruction == "scope-failure") throw new FixtureGuardException("Owned mutation scope failure");
        }
    }
}

internal sealed class FixtureMutationLease : IAsyncDisposable
{
    private readonly string path;
    private readonly string instruction;
    private FileStream? held;
    internal FixtureMutationLease(string path, string instruction)
    {
        this.path = path; this.instruction = instruction;
        held = new(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
    public async ValueTask DisposeAsync()
    {
        await File.WriteAllTextAsync(path + ".lease-disposing", "own private cleanup");
        if (instruction == "hold-dispose")
            while (!File.Exists(path + ".release")) await Task.Delay(20);
        Interlocked.Exchange(ref held, null)?.Dispose();
        await File.WriteAllTextAsync(path + ".lease-disposed", "own private lease");
        if (instruction == "dispose-failure") throw new FixtureGuardException("Owned mutation lease failure");
    }
}
