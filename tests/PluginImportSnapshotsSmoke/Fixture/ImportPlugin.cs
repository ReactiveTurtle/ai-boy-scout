using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModuleContracts.Plugins;

namespace ImportFixture;

public sealed class ImportPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services) => services.AddHostedService<Importer>();
    public void MapEndpoints(IEndpointRouteBuilder endpoints) { }
}

internal sealed class Importer(IServiceScopeFactory scopes, IConfiguration configuration) : IHostedService
{
    // Deliberately retain the SDK record for the entire generation. Root must never retain this
    // plugin type, delegate, metadata or worker. The six-collection test checks the actual loader.
    private PluginImportSnapshot? retained;
    public async Task StartAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var snapshots = scope.ServiceProvider.GetRequiredService<IPluginImportSnapshots>();
        var info = await snapshots.DescribeAsync("repository-review-v1", token) ?? throw new IOException("Missing explicit import assignment.");
        retained = await snapshots.ReadAsync(info.ImportId, token);
        if (retained.SourceId != info.SourceId || retained.Sha256 != info.Sha256) throw new IOException("Snapshot descriptor changed.");
        await File.WriteAllTextAsync(configuration["ImportProof"]!, retained.Json, token);
    }
    public Task StopAsync(CancellationToken token) => Task.CompletedTask;
}
