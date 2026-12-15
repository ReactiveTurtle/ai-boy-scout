using System.Reflection;
using TodoGraph.Api.OpenCode;
using TodoGraph.Domain.Processes;

public class ManualWorkerWire : DispatchProxy
{
    public int Calls { get; private set; }
    public List<object> Payloads { get; } = [];
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        args ??= [];
        switch (method!.Name)
        {
            case nameof(IOpenCodeSessionClient.CreateStageExecutionSessionAsync):
                return Task.FromResult(OpenCodeChatReference.Create("ses_manual_fixture", "http://localhost/session/ses_manual_fixture"));
            case nameof(IOpenCodeSessionClient.AddTaskLogContextAsync):
                if (((OpenCodeStageInput)args[3]!).Workflow?.Selection != StageRouteSelection.Manual) throw new Exception("Manual mode missing before work.");
                return Task.FromResult(true);
            case nameof(IOpenCodeSessionClient.AddUserCommentAsync): return Task.FromResult(true);
            case nameof(IOpenCodeSessionClient.UpdateSessionTitleAsync): return Task.CompletedTask;
            case nameof(IOpenCodeSessionClient.PromptStageAsync):
                var prompt = (string)args[6]!; var resultInstructions = (string)args[7]!;
                if (!prompt.Contains(ProcessRouteInstructions.Content) || !resultInstructions.Contains("selection:\"Manual\"") ||
                    resultInstructions.Contains("Once the required pre-approval work is complete, if approval"))
                    throw new Exception("Actual manual Stage instructions absent or require an extra approval turn.");
                Payloads.Add(new { prompt, resultInstructions }); Calls++;
                return Task.FromResult(new ProcessStageResult(null, null, Calls == 1 ? "Уточните исходные данные перед работой" : null,
                    Calls == 1 ? "Работа требует уточнения" : "Работа выполнена и проверена; готов документ результата", null)
                { Decision = new(null, "Следующую связь выбирает пользователь", null),
                    Artifacts = Calls == 1 ? [] : [new("Результат.md", "# Проверенный результат\n\nСохранён до выбора связи.")] });
            default: throw new Exception("Unexpected manual worker call: " + method.Name);
        }
    }
}
