using System.Globalization;
using System.Text.RegularExpressions;
using ModuleContracts.GitWorkspaces;

namespace TodoGraph.Api.RepositoryReviews;

// Checks coordinates in our bounded server-read Git patch, not a general parser or a patch applier.
internal static class ReviewLineValidator
{
    private static readonly Regex Header = new(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@(?:.*)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static ReviewLineContext Read(GitDiffFile file, ReviewLine selector)
    {
        if (file.Kind != "Text" || file.Version?.Kind != "ContentFingerprint" || file.Patch is null)
            throw new ArgumentException("Комментарий к строке требует доступный текстовый Diff с проверенной версией содержимого.");
        var end = selector.EndNumber ?? selector.Number;
        if (selector.Side is not ("Old" or "New") || selector.Number <= 0 || end < selector.Number || (long)end - selector.Number >= 200)
            throw new ArgumentException("Выберите от 1 до 200 последовательных строк на одной стороне Diff.");
        using var reader = new StringReader(file.Patch);
        long oldNumber = 0, newNumber = 0, oldRemaining = 0, newRemaining = 0;
        var lines = new List<string>(); var characters = 0;
        while (reader.ReadLine() is { } raw)
        {
            if (raw.StartsWith("@@", StringComparison.Ordinal))
            {
                DemandComplete();
                var match = Header.Match(raw);
                if (!match.Success) throw InvalidPatch();
                oldNumber = Number(match.Groups[1]); oldRemaining = Count(match.Groups[2]);
                newNumber = Number(match.Groups[3]); newRemaining = Count(match.Groups[4]);
                if (oldNumber == 0 && oldRemaining > 0 || newNumber == 0 && newRemaining > 0) throw InvalidPatch();
                continue;
            }
            if (oldRemaining == 0 && newRemaining == 0) continue; // File envelope/metadata or an EOF annotation.
            if (raw == "\\ No newline at end of file") continue;
            if (raw.Length == 0 || raw[0] is not (' ' or '+' or '-')) throw InvalidPatch();
            bool oldSide = raw[0] != '+', newSide = raw[0] != '-';
            if (oldSide && oldRemaining == 0 || newSide && newRemaining == 0) throw InvalidPatch();
            var number = selector.Side == "Old" ? oldNumber : newNumber;
            if ((selector.Side == "Old" ? oldSide : newSide) && number >= selector.Number && number <= end)
            {
                if (number != (long)selector.Number + lines.Count)
                    throw new ArgumentException("Диапазон должен состоять из последовательных строк, присутствующих на выбранной стороне Diff.");
                if (raw.Length - 1 > 8000) throw new ArgumentException("Для строк длиннее 8000 символов используйте комментарий ко всему файлу.");
                characters += raw.Length - 1 + (lines.Count == 0 ? 0 : 1);
                if (characters > 32000) throw new ArgumentException("Цитата выбранного диапазона больше 32000 символов. Выберите меньший диапазон.");
                lines.Add(raw[1..]);
            }
            if (oldSide) { oldNumber++; oldRemaining--; }
            if (newSide) { newNumber++; newRemaining--; }
        }
        DemandComplete();
        if (lines.Count != (long)end - selector.Number + 1)
            throw new ArgumentException("Выбранных строк на этой стороне нет в доступном Diff. Выберите показанный диапазон заново.");
        return new(selector.Side, selector.Number, string.Join('\n', lines), selector.EndNumber);

        void DemandComplete() { if (oldRemaining != 0 || newRemaining != 0) throw InvalidPatch(); }
    }

    private static long Number(Group group) => long.TryParse(group.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number <= int.MaxValue
        ? number : throw InvalidPatch();
    private static long Count(Group group) => group.Success ? Number(group) : 1;
    private static InvalidOperationException InvalidPatch() => new("Не удалось проверить адрес строки в серверном Diff. Комментарий не сохранён.");
}
