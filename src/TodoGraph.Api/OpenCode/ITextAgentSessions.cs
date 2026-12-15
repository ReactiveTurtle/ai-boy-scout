using TodoGraph.Application.Processes;
using TodoGraph.Api.OpenCode;

namespace TodoGraph.Api.OpenCode;

public interface ITextAgentSessions
{
    Task<string> CreateSessionAsync(Guid processId, string role, CancellationToken token);
    Task<string> AnswerAsync(ProcessDto process, string sessionId, string messageId, string contract, string context, CancellationToken token);
    Task<string> AnswerWithImagesAsync(ProcessDto process, string sessionId, string messageId, string contract, string context,
        IReadOnlyList<OpenCodeImageInput> images, CancellationToken token) => images.Count == 0
        ? AnswerAsync(process, sessionId, messageId, contract, context, token)
        : throw new InvalidOperationException("Этот агент не поддерживает вложения.");
    Task<string?> ReadAnswerAsync(string sessionId, string messageId, CancellationToken token);
    Task InterruptAsync(string sessionId, CancellationToken token);
    Task<bool> IsActiveAsync(string sessionId, CancellationToken token);
}
