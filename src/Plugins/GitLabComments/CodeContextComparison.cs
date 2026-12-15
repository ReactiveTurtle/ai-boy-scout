namespace TodoGraph.GitLabCommentsPlugin;

internal static class CodeContextComparison
{
    public static CodeFileEvidence Source(CodeText file, int? line, int? end = null) => Evidence(file, file.State, line, end, file.Warning);
    public static CodeFileEvidence Compare(CodeText original, CodeText current, int? line, int? end)
    {
        if (original.State != "Ready") return Evidence(current, "Unknown", null, null, "Исходная версия не подтверждена; сравнение не выполнено.");
        if (current.State == "Missing") return Evidence(current, "Deleted", null, null, current.Warning);
        if (current.State != "Ready") return Evidence(current, "Unknown", null, null, current.Warning);
        if (original.Hash == current.Hash) return Evidence(current, "Preserved", line, end, "Содержимое исходного файла сохранено (переводы строк LF/CRLF считаются одинаковыми).");
        if (line is null || end is null) return Evidence(current, "Unknown", null, null, "Файл изменился; комментарий к прежней стороне diff или точный диапазон не подтверждён. Нельзя объявить замечание исправленным.");
        var lines = original.Normalized!.Split('\n');
        if (line < 1 || end < line || end > lines.Length || end - line > 100)
            return Evidence(current, "Unknown", null, null, "Исходный диапазон отсутствует или слишком велик.");
        var start = Math.Max(0, line.Value - 4); var stop = Math.Min(lines.Length, end.Value + 3);
        var fragment = string.Join('\n', lines[start..stop]);
        if (fragment.Count(c => !char.IsWhiteSpace(c)) < 8 || fragment.Length > 6000)
            return Evidence(current, "Unknown", null, null, "Исходный фрагмент недостаточен для однозначного сопоставления.");
        var index = current.Normalized!.IndexOf(fragment, StringComparison.Ordinal);
        if (index < 0) return Evidence(current, "Changed", null, null, "Точное исходное окружение не найдено: контекст изменён. Это не доказательство исправления замечания.");
        if (current.Normalized.IndexOf(fragment, index + 1, StringComparison.Ordinal) >= 0)
            return Evidence(current, "Unknown", null, null, "Найдено несколько одинаковых исходных фрагментов; новая позиция не угадывается.");
        var moved = current.Normalized.AsSpan(0, index).Count('\n') + 1 + (line.Value - 1 - start);
        return Evidence(current, "Located", moved, moved + end.Value - line.Value, "Единственный точный исходный фрагмент найден. Это текстовое соответствие, не проверка корректности или исправления.");
    }
    private static CodeFileEvidence Evidence(CodeText file, string state, int? line, int? end, string? warning)
    {
        string? excerpt = null; int? first = null;
        if (file.Text is not null)
        {
            var lines = file.Normalized!.Split('\n');
            var start = line is > 0 && line <= lines.Length ? Math.Max(0, line.Value - 4) : 0;
            var stop = line is > 0 && line <= lines.Length ? Math.Min(lines.Length, Math.Max(line.Value, end ?? line.Value) + 3) : Math.Min(lines.Length, 12);
            if (stop - start <= 110)
            {
                var value = string.Join('\n', lines[start..stop]);
                if (value.Length <= 6000) { excerpt = value; first = start + 1; }
            }
            if (excerpt is null) warning = (warning is null ? "" : warning + " ") + "Фрагмент превышает лимит 6000 символов/110 строк и не включён.";
            else if (line is null) warning = (warning is null ? "" : warning + " ") + "Показано только начало файла, не сопоставленная строка комментария.";
        }
        return new(state, file.Path, file.Revision, file.Hash, first, excerpt, warning);
    }
}
