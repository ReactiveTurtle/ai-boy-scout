namespace TodoGraph.Api.Materials;

public static class TaskMaterialsRegistration
{
    public static IHttpClientBuilder AddTaskMaterialsOpenCode(this IServiceCollection services) =>
        services.AddHttpClient<TaskMaterialsOpenCode>(client =>
        {
            // HttpClient requires an absolute base before invoking its handler. The synthetic host
            // is never contacted: MaterialsOpenCodeHandler discovers/authenticates the shared service.
            client.BaseAddress = new Uri("http://opencode.local/");
            client.Timeout = Timeout.InfiniteTimeSpan;
        }).ConfigurePrimaryHttpMessageHandler(provider => new MaterialsOpenCodeHandler(provider.GetRequiredService<ModuleContracts.Sessions.Transport.ISessionTransport>())).RemoveAllLoggers();
}
