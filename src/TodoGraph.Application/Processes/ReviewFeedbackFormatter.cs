using System.Text;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Application.Processes;

internal static class ReviewFeedbackFormatter
{
    public static string Format(ProcessRun run, IReadOnlyList<ArtifactCommentDto> selected)
    {
        var result = new StringBuilder("# Переданные замечания\n\nЗамечания не являются одобрением или разрешением расширить задачу.\n");
        foreach (var group in selected.GroupBy(item => item.ArtifactId))
        {
            var artifact = run.Artifacts.Single(item => item.Id == group.Key && item.Kind == ProcessArtifactKind.Markdown);
            result.AppendLine($"\n## {artifact.Name}\nArtifact ID (точная версия): {artifact.Id}\nMarkdown:\n{artifact.Content}\nЗамечания:");
            foreach (var comment in group)
            {
                result.AppendLine($"\n### Comment ID: {comment.Id}");
                if (comment.Anchor is { } anchor) result.AppendLine($"Строки Markdown: {anchor.StartLine}–{anchor.EndLine}\nТочная цитата:\n{anchor.QuotedText}");
                result.AppendLine(comment.Text);
                if (comment.Images.Count > 0) result.AppendLine("Вложения к этому замечанию: " + string.Join(", ", comment.Images.Select(image => image.FileName)));
            }
            var latest = artifact;
            while (run.Artifacts.SingleOrDefault(item => item.Kind == ProcessArtifactKind.Markdown && item.SourceArtifactId == latest.Id) is { } next) latest = next;
            if (latest.Id != artifact.Id) result.AppendLine($"\nАктуальная редакция этого документа: {latest.Id}\nНазначение: {latest.DocumentType}\nMarkdown:\n{latest.Content}\nНомера строк исходной редакции не переназначать автоматически.");
        }
        return result.ToString();
    }
}
