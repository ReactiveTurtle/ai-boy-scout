namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class TelegramSettingsRecord
{
    public int Id { get; set; }
    public string? ProtectedBotToken { get; set; }
    public string? BotUsername { get; set; }
    public long? ChatId { get; set; }
    public string? ChatName { get; set; }
    public string? BindingCode { get; set; }
    public DateTimeOffset? BindingExpiresAt { get; set; }
    public long? UpdateOffset { get; set; }
    public string? AppUrl { get; set; }
    public string? LastError { get; set; }
}

public sealed class TelegramDeliveryRecord
{
    public string Id { get; set; } = string.Empty;
    public DateTimeOffset SentAt { get; set; }
}

public sealed class TelegramInteractionRecord
{
    public string Id { get; set; } = string.Empty;
    public string BotUsername { get; set; } = string.Empty;
    public long ChatId { get; set; }
    public long MessageId { get; set; }
    public string RequestJson { get; set; } = string.Empty;
    public string StateJson { get; set; } = string.Empty;
    public long? LastUpdateId { get; set; }
    public bool Completed { get; set; }
    public bool NeedsPrompt { get; set; }
    public bool NeedsKeyboard { get; set; }
    public bool ResolutionSynced { get; set; }
}
