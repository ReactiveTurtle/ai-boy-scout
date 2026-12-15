namespace TodoGraph.Domain.Processes;

public sealed record OpenCodeChatReference
{
    private OpenCodeChatReference(string sessionId, string chatUrl)
    {
        SessionId = sessionId;
        ChatUrl = chatUrl;
    }

    public string SessionId { get; }
    public string ChatUrl { get; }

    public static OpenCodeChatReference Create(string sessionId, string chatUrl)
    {
        var normalizedSessionId = sessionId?.Trim();
        var normalizedChatUrl = chatUrl?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedSessionId))
            throw new ArgumentException("An OpenCode session ID is required.", nameof(sessionId));
        if (!Uri.TryCreate(normalizedChatUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("An OpenCode chat URL must be an absolute HTTP(S) URL.", nameof(chatUrl));

        return new OpenCodeChatReference(normalizedSessionId, uri.AbsoluteUri);
    }
}
