using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.Vk;

public sealed class VkGate
{
    public SemaphoreSlim Mutex { get; } = new(1, 1);
}

// Retains access to existing connections; configuration belongs to neither this helper nor the retired page.
public sealed class VkTokenProtector(IDataProtectionProvider protection)
{
    private readonly IDataProtector protector = protection.CreateProtector("TodoGraph.VK.CommunityToken.v1");

    internal string Unprotect(VkSettingsRecord settings)
    {
        try { return protector.Unprotect(settings.ProtectedToken); }
        catch (CryptographicException) { throw new VkConnectionException("Не удалось прочитать сохранённый токен VK."); }
    }
}
