using System.Text.Json;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Api.OpenCode;

public static class InboxReplyImages
{
    public static async Task<(T Payload, IReadOnlyList<InboxImage> Images)> ReadAsync<T>(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType) throw new ArgumentException("Передайте ответ и изображения как multipart/form-data.");
        var form = await request.ReadFormAsync(ct);
        var payload = JsonSerializer.Deserialize<T>(form["payload"].ToString(), new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new ArgumentException("Не передан ответ на вопрос.");
        var images = new List<InboxImage>();
        long total = 0;
        foreach (var file in form.Files)
        {
            if (file.Name != "images") throw new ArgumentException("Неизвестное поле вложения.");
            if (file.Length is <= 0 or > ArtifactImage.MaxBytes) throw new ArgumentException("Каждое изображение должно быть размером от 1 байта до 10 МБ.");
            total += file.Length;
            if (total > 25 * 1024 * 1024) throw new ArgumentException("Общий размер изображений не должен превышать 25 МБ.");
            var name = Path.GetFileName(file.FileName.Replace('\\', '/'));
            if (string.IsNullOrWhiteSpace(name) || name.Length > 255) throw new ArgumentException("Укажите имя изображения длиной до 255 символов.");
            await using var stream = file.OpenReadStream();
            var bytes = new byte[(int)file.Length];
            await stream.ReadExactlyAsync(bytes, ct);
            images.Add(new(name, ArtifactImage.FromBytes(bytes)));
        }
        if (images.Count == 0) throw new ArgumentException("Прикрепите хотя бы одно изображение.");
        return (payload, images);
    }

    public static async Task StoreAsync(OpenCodeInboxItem item, IReadOnlyList<InboxImage> images, IProcessRunRepository runs, CancellationToken ct)
    {
        if (item.WorkOwnerId is not { } taskId || item.ProcessRunId is not { } runId)
            throw new ArgumentException("Изображения поддерживаются в ответах на вопросы задач.");
        var run = await runs.GetForProjectTaskAsync(taskId, ct);
        if (run?.Id != runId || item.Kind == "Question" && run.CurrentStageExecution?.OpenCodeChat?.SessionId != item.SessionId)
            throw new InvalidOperationException("Запрос уже изменился. Обновите входящие.");
        run.RecordInboxImages(item.Id, images);
        await runs.SaveAsync(taskId, run, ct);
    }
}
