using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Workshop;
using TodoGraph.Plugins.Host;

internal static class WorkshopDeploymentFixture
{
    // Real FIFO implementation, owned lock files only. Never acquire production
    // deployment admission from a test already holding the production build lock.
    public static string Configure(IServiceCollection services, string output)
    {
        var workspace = Path.Combine(output, "deployment-workspace");
        var scripts = Path.Combine(workspace, "scripts"); Directory.CreateDirectory(scripts);
        foreach (var name in new[] { "invoke-verify.ps1", "invoke-update.ps1", "workspace-lock.ps1", "wish-lock-lifecycle.ps1", "install-todograph-autostart.ps1", "remove-todograph-autostart.ps1" })
            File.Copy(Path.GetFullPath(Path.Combine("scripts", name)), Path.Combine(scripts, name), true);
        var wrapper = Path.Combine(scripts, "invoke-verify.ps1");
        services.AddSingleton<IWorkshopDeploymentAdmission>(new WorkshopDeploymentAdmission((id, request, token) =>
            HostDeploymentActivity.EnterAsync(wrapper, "fixture-workshop-" + request.ToString("N"), "Owned workshop assignment " + id, _ => { }, token)));
        return workspace;
    }
}
