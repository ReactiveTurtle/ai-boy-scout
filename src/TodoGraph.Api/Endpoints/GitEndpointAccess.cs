using System.Net;

namespace TodoGraph.Api.Endpoints;

internal static class GitEndpointAccess
{
    internal static RouteGroupBuilder CreateGroup(IEndpointRouteBuilder endpoints, string route)
    {
        var group = endpoints.MapGroup(route);
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (http.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) ||
                http.Request.Headers.TryGetValue("Origin", out var value) &&
                (!Uri.TryCreate(value.ToString(), UriKind.Absolute, out var origin) || !origin.IsLoopback ||
                 !origin.Authority.Equals(http.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            return await next(context);
        });
        return group;
    }
}
