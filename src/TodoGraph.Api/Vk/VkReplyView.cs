using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Api.Vk;

internal static class VkReplyView
{
    // Three option rows + navigation + Done + Reject fit VK's six inline rows.
    public const int PageSize = 3;
    public const string PendingTitle = "🟡 Надо решить";

    public static (string Text, VkKeyboard Keyboard) Render(VkInteractionRecord record,
        VkRequestSnapshot request, VkReplyDraft draft, string? appUrl)
    {
        var item = request.Item;
        var rows = new List<VkButton[]>();
        VkButton Button(string text, string command) => new(Crop(text, 39), $"r:{record.Id}:{draft.Revision}:{command}");
        void Navigation(int count)
        {
            var pages = new List<VkButton>();
            if (draft.Page > 0) pages.Add(Button("← Варианты", $"p{draft.Page - 1}"));
            if ((draft.Page + 1) * PageSize < count) pages.Add(Button("Варианты →", $"p{draft.Page + 1}"));
            if (pages.Count > 0) rows.Add(pages.ToArray());
        }
        var caption = $"TodoGraph · {item.TaskNumber} {item.TaskTitle ?? item.SessionTitle}";
        string body;
        string instructions;
        if (item.Kind == "Permission")
        {
            body = $"Запрос разрешения: {item.Permission!.Permission}\n{string.Join("\n", item.Permission.Patterns)}";
            rows.Add([Button("Разрешить один раз", "once")]);
            rows.Add([Button("Разрешать всегда", "always"), Button("Отклонить", "reject")]);
            instructions = "Выберите действие кнопкой ниже.";
        }
        else if (item.Kind == "Question")
        {
            var question = item.Question!.Questions[draft.Step];
            body = $"Вопрос {draft.Step + 1} из {item.Question.Questions.Length}: {question.Question}";
            foreach (var (option, index) in question.Options.Select((option, index) => (option, index)).Skip(draft.Page * PageSize).Take(PageSize))
            {
                rows.Add([Button((draft.Selected.Contains(option.Label, StringComparer.Ordinal) ? "✓ " : "") + option.Label, $"o{index}")]);
                body += $"\n\n{option.Label}: {option.Description}";
            }
            Navigation(question.Options.Length);
            if (question.Multiple) rows.Add([Button($"Готово · {draft.Selected.Count}", "done")]);
            rows.Add([Button("Отклонить запрос", "reject")]);
            instructions = question.Multiple ? "Выберите ответы и нажмите «Готово»." : "Выберите ответ кнопкой.";
            if (question.Custom) instructions += " Свой вариант отправьте функцией VK «Ответить» на это сообщение.";
        }
        else if (request.EffectiveForm is { Actions.Count: > 0 } workflow)
        {
            if (draft.Step < workflow.Fields.Count)
            {
                var field = workflow.Fields[draft.Step];
                body = $"{item.UserPrompt}\n\nПоле {draft.Step + 1} из {workflow.Fields.Count}: {field.Label}";
                if (field.Kind == StageInputKind.Checkbox) rows.Add([Button("Да", "true"), Button("Нет", "false")]);
                if (!field.Required) rows.Add([Button("Пропустить", "skip")]);
                instructions = field.Kind == StageInputKind.Checkbox ? "Выберите значение кнопкой." : "Отправьте значение функцией VK «Ответить» на это сообщение.";
                if (field.Required) instructions += " Обязательное поле.";
            }
            else
            {
                body = $"{item.UserPrompt}\n\n" + string.Join("\n", workflow.Fields.Select(field => $"{field.Label}: {draft.Values.GetValueOrDefault(field.Id)}"));
                foreach (var (action, index) in workflow.Actions.Select((action, index) => (action, index)).Skip(draft.Page * PageSize).Take(PageSize))
                    rows.Add([Button(action.Label, $"a{index}")]);
                Navigation(workflow.Actions.Count);
                if (request.ArtifactIds.Length > 0) body = "Действие относится к версиям документов:\n" + string.Join("\n", request.ArtifactNames) + "\n\n" + body;
                instructions = "Проверьте данные и документы по ссылке, затем выберите действие. Одобрение отправляется только явной кнопкой одобрения.";
            }
        }
        else
        {
            body = item.UserPrompt ?? "Нужен ваш ответ.";
            instructions = "Отправьте текст функцией VK «Ответить» на это сообщение.";
        }
        var link = appUrl is not null && item.ProjectId is { } project && item.ProjectTaskId is { } task ? $"\n\n{appUrl}/projects/{project}/tasks/{task}" : "";
        return ($"{PendingTitle}\n\n{Crop(caption + "\n\n" + body, 2800)}\n\n{instructions}{link}", new(rows.ToArray()));
    }

    private static string Crop(string text, int length) => text.Length <= length ? text
        : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)] + "…";

    public static string Resolution(VkRequestSnapshot request, VkReplyDraft draft, VkPromptDraft prompt)
    {
        var status = draft.ResolutionStatus switch
        {
            "Rejected" => "⛔ Отклонено", "Reformulated" => "↪ Запрошено уточнение", "Outdated" => "Закрыто: запрос больше не актуален",
            "Resolved" => "✅ Решено", _ => "📝 Ответ сохранён; запрос ещё не отправлен агенту",
        };
        var answer = draft.ResolutionText ?? prompt.Answer ?? "Текст ответа недоступен.";
        if (draft.ResolutionStatus == "Resolved")
        {
            if (request.Item.Kind == "Question" && prompt.Step < draft.Answers.Count) answer = string.Join("; ", draft.Answers[prompt.Step]);
            else if (request.EffectiveForm is { } workflow && draft.ActionId is { } actionId)
            {
                var action = workflow.Actions.SingleOrDefault(item => item.Id == actionId)?.Label ?? actionId;
                if (prompt.Step < workflow.Fields.Count)
                {
                    var field = workflow.Fields[prompt.Step];
                    var value = draft.Values.GetValueOrDefault(field.Id) ?? "";
                    answer = (field.Kind == StageInputKind.Checkbox ? value == "true" ? "Да" : "Нет" : value) + "\n\nДействие: " + action;
                }
            }
        }
        var original = prompt.Text.StartsWith(PendingTitle + "\n\n", StringComparison.Ordinal) ? prompt.Text[(PendingTitle.Length + 2)..] : prompt.Text;
        return $"{status}\n\n{Crop(original, 2100)}\n\n💬 Ответ:\n{Crop(answer, 1700)}";
    }
}
