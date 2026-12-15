using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace TodoGraph.Api.OpenCode;

internal static class HostHttpAddress
{
    internal static string? Read(IServer? server) => server?.Features.Get<IServerAddressesFeature>()?.Addresses
        .Select(address => address.Replace("://*:", "://127.0.0.1:").Replace("://+:", "://127.0.0.1:")
            .Replace("://0.0.0.0:", "://127.0.0.1:").Replace("://[::]:", "://[::1]:"))
        .FirstOrDefault(address => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsLoopback && uri.Scheme == "http");
}
