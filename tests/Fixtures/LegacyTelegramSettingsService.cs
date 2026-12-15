using System.Security.Cryptography;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.Telegram;

// Test-only connection setup for historical inbox/transport fixtures.

public sealed record TelegramSettingsDto(
    bool Configured, string? BotUsername, bool Connected, string? ChatName,
    string? BindingUrl, DateTimeOffset? BindingExpiresAt, string? AppUrl, string? LastError);

public sealed class TelegramSettingsService(
    TodoGraphDbContext db, TelegramBotClient bot, IDataProtectionProvider protection, TelegramGate gate)
{
    private readonly IDataProtector protector = protection.CreateProtector("TodoGraph.Telegram.BotToken.v1");

    // A fixed synthetic 240×120 swatch. Testing the bot never reads images from a task or the filesystem.
    private const string TestPng = "iVBORw0KGgoAAAANSUhEUgAAAPAAAAB4CAIAAABD1OhwAAABJUlEQVR42u3SMQ0AIAwAwYpANjMSUcDAWBmk5ZJT8PnY50IbIQGGBkODocHQGBoMDYYGQ4OhMTR8MPSYC54zNIY2NIYGQ4OhMbShMbShMTQYGgyNoQ2NoQ2NocHQYGgMbWgMrSaGBkODoTG0oTE0GBoMDYbG0IbG0GBoMDQYGkMbGkODocHQYGgMbWgMDYYGQ2NoQ2NoQ2NoMDQYGkMbGkMbGkODocHQGNrQGNrQGBoMDYbG0IbG0GBoMDQYGkMbGkODocHQYGgMbWgMDYYGQ4OhMbShMTQYGgwNhsbQhsbQYGgwNIY2NIY2NIYGQ4OhMbShMbShMTQYGgyNoQ2NoaXE0GBoMDSGNjSGhh5DQxWGxtBgaDA0GBpDg6HB0GBoMDSGhuISg/735993J6AAAAAASUVORK5CYII=";

    public async Task<TelegramSettingsDto> GetAsync(CancellationToken ct)
    {
        var settings = await db.TelegramSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        return ToDto(settings);
    }

    public async Task<TelegramSettingsDto> ConnectAsync(string token, string? appUrl, CancellationToken ct)
    {
        token = token.Trim();
        if (!Regex.IsMatch(token, @"^\d+:[A-Za-z0-9_-]{20,}$", RegexOptions.CultureInvariant) || token.Length > 256)
            throw new ArgumentException("Введите токен бота, полученный от @BotFather.");
        appUrl = NormalizeAppUrl(appUrl);
        await gate.Mutex.WaitAsync(ct);
        try
        {
            var me = await bot.GetMeAsync(token, ct);
            var settings = await db.TelegramSettings.SingleOrDefaultAsync(ct);
            if (settings is null)
            {
                settings = new TelegramSettingsRecord { Id = 1 };
                db.TelegramSettings.Add(settings);
            }
            settings.ProtectedBotToken = protector.Protect(token);
            settings.BotUsername = me.GetProperty("username").GetString();
            settings.ChatId = null;
            settings.ChatName = null;
            settings.UpdateOffset = null;
            settings.BindingCode = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            settings.BindingExpiresAt = DateTimeOffset.UtcNow.AddMinutes(15);
            settings.AppUrl = appUrl;
            settings.LastError = null;
            await db.SaveChangesAsync(ct);
            return ToDto(settings);
        }
        finally { gate.Mutex.Release(); }
    }

    public async Task DisconnectAsync(CancellationToken ct)
    {
        await gate.Mutex.WaitAsync(ct);
        try
        {
            await db.TelegramSettings.ExecuteDeleteAsync(ct);
        }
        finally { gate.Mutex.Release(); }
    }

    public async Task TestAsync(CancellationToken ct)
    {
        await gate.Mutex.WaitAsync(ct);
        try
        {
            var settings = await db.TelegramSettings.SingleOrDefaultAsync(ct);
            if (settings?.ChatId is not { } chatId || settings.ProtectedBotToken is null)
                throw new ArgumentException("Сначала откройте ссылку привязки и нажмите Start в Telegram.");
            // This adapter now lives outside the host assembly. Preserve the historical
            // fake-transport image scenario without widening the production client's internal API.
            var upload = typeof(TelegramBotClient).GetMethod("SendImageAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Legacy fixture image transport is unavailable.");
            await (Task)upload.Invoke(bot, [Unprotect(settings), chatId,
                "TodoGraph: проверка доставки. Это нейтральная картинка, не связанная ни с одной задачей.",
                Convert.FromBase64String(TestPng), "image/png", ct])!;
            settings.LastError = null;
            await db.SaveChangesAsync(ct);
        }
        finally { gate.Mutex.Release(); }
    }

    internal string Unprotect(TelegramSettingsRecord settings)
    {
        try { return protector.Unprotect(settings.ProtectedBotToken!); }
        catch (CryptographicException)
        {
            throw new TelegramConnectionException("Не удалось прочитать сохранённый токен. Подключите бота заново.");
        }
    }

    private static string? NormalizeAppUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Length > 500 || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("Укажите HTTP(S)-адрес TodoGraph без параметров, пароля и фрагмента.");
        var normalized = uri.AbsoluteUri.TrimEnd('/');
        if (normalized.Length > 500)
            throw new ArgumentException("Адрес TodoGraph слишком длинный. Используйте адрес длиной до 500 символов после URL-кодирования.");
        return normalized;
    }

    private static TelegramSettingsDto ToDto(TelegramSettingsRecord? settings)
    {
        var binding = settings?.BindingCode is not null && settings.BindingExpiresAt > DateTimeOffset.UtcNow;
        return new(settings?.ProtectedBotToken is not null, settings?.BotUsername, settings?.ChatId is not null,
            settings?.ChatName, binding ? $"https://t.me/{settings!.BotUsername}?start={settings.BindingCode}" : null,
            binding ? settings!.BindingExpiresAt : null, settings?.AppUrl, settings?.LastError);
    }
}
