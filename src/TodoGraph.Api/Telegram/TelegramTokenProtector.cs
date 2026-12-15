using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.Telegram;

public sealed class TelegramGate
{
    public SemaphoreSlim Mutex { get; } = new(1, 1);
}

public sealed class TelegramTokenProtector(IDataProtectionProvider protection)
{
    private readonly IDataProtector protector = protection.CreateProtector("TodoGraph.Telegram.BotToken.v1");

    internal string Unprotect(TelegramSettingsRecord settings)
    {
        try { return protector.Unprotect(settings.ProtectedBotToken!); }
        catch (CryptographicException) { throw new TelegramConnectionException("Не удалось прочитать сохранённый токен. Telegram настраивается в AInbox."); }
    }
}
