using System.Reflection;
using Microsoft.AspNetCore.DataProtection;
using TodoGraph.Api;
using TodoGraph.Api.Materials;
using TodoGraph.Api.Telegram;
using TodoGraph.Api.Vk;
using TodoGraph.Infrastructure.Persistence.Entities;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");
var root = Path.GetFullPath(Path.Combine("artifacts", "settings-removal", "backend-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
var assembly = typeof(TodoGraphModule).Assembly;
foreach (var type in new[] { "Endpoints.GitLabSettingsEndpoints", "Endpoints.VkSettingsEndpoints", "Endpoints.TelegramSettingsEndpoints", "Vk.VkSettingsService", "Telegram.TelegramSettingsService" })
    Check(assembly.GetType("TodoGraph.Api." + type) is null, "Retired type is still shipped: " + type);
Check(typeof(TodoGraph.Application.GitLab.GitLabReviewHandler).Assembly.GetType("TodoGraph.Application.GitLab.GitLabUserSettingsHandler") is null,
    "Retired GitLab configuration handler is still shipped.");

// Previously configured credentials must remain readable using the exact old DataProtection purposes.
var protection = new EphemeralDataProtectionProvider();
var telegram = new TelegramSettingsRecord { Id = 1, ProtectedBotToken = protection.CreateProtector("TodoGraph.Telegram.BotToken.v1").Protect("fixture-telegram-token") };
var vk = new VkSettingsRecord { Id = 1, ProtectedToken = protection.CreateProtector("TodoGraph.VK.CommunityToken.v1").Protect("fixture-vk-token") };
Check(ReadToken(new TelegramTokenProtector(protection), telegram) == "fixture-telegram-token", "Existing Telegram protection purpose changed.");
Check(ReadToken(new VkTokenProtector(protection), vk) == "fixture-vk-token", "Existing VK protection purpose changed.");
telegram.ProtectedBotToken = protection.CreateProtector("unrelated-purpose").Protect("fixture");
vk.ProtectedToken = protection.CreateProtector("unrelated-purpose").Protect("fixture");
Refuses<TelegramConnectionException>(() => ReadToken(new TelegramTokenProtector(protection), telegram));
Refuses<VkConnectionException>(() => ReadToken(new VkTokenProtector(protection), vk));

var store = new MaterialSnapshotStore(root);
Check((await store.SettingsAsync(default)).ArchiveAfterDays == 7, "Default archive policy changed.");
var file = Path.Combine(root, "settings.json");
const string existing = "{\"archiveAfterDays\":30}";
await File.WriteAllTextAsync(file, existing);
Check((await store.SettingsAsync(default)).ArchiveAfterDays == 30, "Existing archive policy was ignored.");
Check((await new MaterialSnapshotStore(root).SettingsAsync(default)).ArchiveAfterDays == 30, "Restart lost existing archive policy.");
Check(await File.ReadAllTextAsync(file) == existing, "Reading rewrote existing archive settings.");
Check(typeof(MaterialSnapshotStore).GetMethod("SaveSettingsAsync") is null, "Retired configuration writer is still shipped.");
await File.WriteAllTextAsync(Path.Combine(root, "result.json"), "{\"passed\":true,\"removedProductionTypes\":true,\"legacyTokenPurposes\":true,\"wrongPurposeRejected\":true,\"existingPolicyPreserved\":true}");
Console.WriteLine("PASS settings removal assembly/credentials/policy checks. No database or running host used. Evidence: " + root);

static string ReadToken(object reader, object record) => (string)reader.GetType()
    .GetMethod("Unprotect", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(reader, [record])!;
static void Refuses<T>(Action action) where T : Exception
{
    try { action(); }
    catch (TargetInvocationException error) when (error.InnerException is T) { return; }
    throw new InvalidOperationException("A wrong-purpose token was not rejected with " + typeof(T).Name);
}
static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
