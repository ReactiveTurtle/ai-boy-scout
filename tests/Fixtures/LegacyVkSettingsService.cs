using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.Vk;

// Test-only connection setup for historical inbox/transport fixtures.

public sealed record VkSettingsDto(bool Configured, long? GroupId, string? GroupName, bool Connected,
    string? ChatName, string? BindingUrl, string? BindingCommand, DateTimeOffset? BindingExpiresAt, string? AppUrl, string? LastError);

public sealed class VkSettingsService(TodoGraphDbContext db, VkBotClient bot, IDataProtectionProvider protection, VkGate gate)
{
    private readonly IDataProtector protector = protection.CreateProtector("TodoGraph.VK.CommunityToken.v1");

    public async Task<VkSettingsDto> GetAsync(CancellationToken ct) => ToDto(await db.VkSettings.AsNoTracking().SingleOrDefaultAsync(ct));

    public async Task<VkSettingsDto> ConnectAsync(long groupId, string token, string? appUrl, CancellationToken ct)
    {
        token = token.Trim();
        if (groupId <= 0 || groupId >= 2_000_000_000) throw new ArgumentException("Введите положительный числовой ID сообщества VK.");
        if (token.Length is < 20 or > 512 || token.Any(char.IsWhiteSpace) || token.Any(char.IsControl))
            throw new ArgumentException("Введите ключ доступа сообщества VK с правом работы с сообщениями.");
        var url = NormalizeAppUrl(appUrl);
        await gate.Mutex.WaitAsync(ct);
        try
        {
            var result = await bot.GetGroupAsync(token, groupId, ct);
            var groups = result.ValueKind == System.Text.Json.JsonValueKind.Array ? result : result.GetProperty("groups");
            var group = groups.EnumerateArray().SingleOrDefault();
            if (group.ValueKind != System.Text.Json.JsonValueKind.Object || group.GetProperty("id").GetInt64() != groupId)
                throw new ArgumentException("VK не нашёл указанное сообщество.");
            // This verifies that the token can actually use Bots Long Poll for this community.
            var server = await bot.GetLongPollServerAsync(token, groupId, ct);
            var settings = await db.VkSettings.SingleOrDefaultAsync(ct);
            if (settings is null) { settings = new() { Id = 1 }; db.VkSettings.Add(settings); }
            settings.ProtectedToken = protector.Protect(token);
            settings.GroupId = groupId;
            settings.GroupName = group.GetProperty("name").GetString() ?? $"club{groupId}";
            settings.PeerId = null;
            settings.BindingCode = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            settings.BindingExpiresAt = DateTimeOffset.UtcNow.AddMinutes(15);
            settings.ConnectionId = Guid.NewGuid().ToString("N");
            settings.LongPollTs = server.GetProperty("ts").ToString();
            settings.AppUrl = url;
            settings.LastError = null;
            await db.SaveChangesAsync(ct);
            return ToDto(settings);
        }
        finally { gate.Mutex.Release(); }
    }

    public async Task DisconnectAsync(CancellationToken ct)
    {
        await gate.Mutex.WaitAsync(ct);
        try { await db.VkSettings.ExecuteDeleteAsync(ct); }
        finally { gate.Mutex.Release(); }
    }

    public async Task TestAsync(CancellationToken ct)
    {
        await gate.Mutex.WaitAsync(ct);
        try
        {
            var settings = await db.VkSettings.SingleOrDefaultAsync(ct);
            if (settings?.PeerId is not { } peer) throw new ArgumentException("Сначала привяжите личный диалог VK одноразовой командой.");
            await bot.SendAsync(Unprotect(settings), peer, "TodoGraph: тестовое уведомление. Подключение VK работает.", new([]), Guid.NewGuid().ToString("N"), ct);
            settings.LastError = null;
            await db.SaveChangesAsync(ct);
        }
        finally { gate.Mutex.Release(); }
    }

    internal string Unprotect(VkSettingsRecord settings)
    {
        try { return protector.Unprotect(settings.ProtectedToken); }
        catch (CryptographicException) { throw new VkConnectionException("Не удалось прочитать токен VK. Подключите сообщество заново."); }
    }

    private static string? NormalizeAppUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Length > 500 || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || uri.AbsoluteUri.Length > 500)
            throw new ArgumentException("Укажите HTTP(S)-адрес TodoGraph до 500 символов без параметров, пароля и фрагмента.");
        return uri.AbsoluteUri.TrimEnd('/');
    }

    private static VkSettingsDto ToDto(VkSettingsRecord? settings)
    {
        var binding = settings?.BindingCode is not null && settings.BindingExpiresAt > DateTimeOffset.UtcNow;
        return new(settings is not null, settings?.GroupId, settings?.GroupName, settings?.PeerId is not null,
            settings?.PeerId is { } peer ? $"vk.com/id{peer}" : null,
            settings is not null ? $"https://vk.me/club{settings.GroupId}" : null,
            binding ? $"/start {settings!.BindingCode}" : null, binding ? settings!.BindingExpiresAt : null, settings?.AppUrl, settings?.LastError);
    }
}
