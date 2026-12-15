using System.Text;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Api.Applications;

// Candidate writes never touch the selected profile/helper tree. Publication copies the reviewed
// bytes into one new version before the profile manifest selects that version atomically.
public static class ApplicationLaunchFiles
{
    public const int MaxFiles = 64;
    public const int MaxFileBytes = 65536;
    public const int MaxTotalBytes = 262144;
    public static void Validate(ApplicationProfileFile[]? files)
    {
        if (files is null) return;
        if (files.Length > MaxFiles) throw new ArgumentException("В пакете launch может быть до 64 вспомогательных файлов.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var total = 0;
        foreach (var file in files)
        {
            if (file is null || string.IsNullOrWhiteSpace(file.Path) || file.Path.Length > 240 || Path.IsPathRooted(file.Path))
                throw new ArgumentException("Укажите относительный путь файла пакета launch.");
            var parts = file.Path.Replace('\\', '/').Split('/');
            if (parts.Any(part => part is "" or "." or ".." || part.EndsWith(' ') || part.EndsWith('.') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || IsDeviceName(part)) || !names.Add(string.Join('/', parts)))
                throw new ArgumentException("Пути файлов launch должны быть уникальными и не выходить из пакета.");
            if (file.Content is null) throw new ArgumentException("Отсутствует содержимое файла launch.");
            var bytes = Encoding.UTF8.GetByteCount(file.Content);
            total += bytes;
            if (bytes > MaxFileBytes || total > MaxTotalBytes)
                throw new ArgumentException("Лимит файла launch — 64 KiB UTF-8, всего пакета — 256 KiB.");
        }
        foreach (var name in names)
        {
            var parts = name.Split('/');
            for (var count = 1; count < parts.Length; count++)
                if (names.Contains(string.Join('/', parts.Take(count))))
                    throw new ArgumentException("Файл launch не может одновременно быть каталогом другого файла.");
        }
    }

    private static bool IsDeviceName(string part)
    {
        var name = part.Split('.')[0];
        return name.Equals("CON", StringComparison.OrdinalIgnoreCase) || name.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("AUX", StringComparison.OrdinalIgnoreCase) || name.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            name.Length == 4 && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
            (name[3] is >= '1' and <= '9' or '¹' or '²' or '³');
    }

    public static string ReadContent(string path)
    {
        // Bound the actual read, not just a racy pre-read FileInfo.Length. Permit an optional UTF-8 BOM.
        using var stream = File.OpenRead(path);
        var bytes = new byte[MaxFileBytes + 4];
        var count = 0;
        while (count < bytes.Length)
        {
            var read = stream.Read(bytes, count, bytes.Length - count);
            if (read == 0) break;
            count += read;
        }
        var start = count >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
        if (count - start > MaxFileBytes) throw new ArgumentException("Файл launch превышает 64 KiB UTF-8.");
        return new UTF8Encoding(false, true).GetString(bytes, start, count - start);
    }

    public static ApplicationProfileFile[]? Publish(Project project, string revision, ApplicationProfileFile[]? files)
    {
        if (files is null) return null;
        Validate(files);
        return files.Select(file =>
        {
            var relative = $".todograph/launch/versions/{revision}/files/{file.Path.Replace('\\', '/')}";
            var target = Path.GetFullPath(Path.Combine(project.FullPath, relative));
            NoLinks(project.FullPath, target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            NoLinks(project.FullPath, target);
            var extension = Path.GetExtension(target);
            var bom = extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase) || extension.Equals(".psm1", StringComparison.OrdinalIgnoreCase) || extension.Equals(".psd1", StringComparison.OrdinalIgnoreCase);
            File.WriteAllText(target, file.Content, new UTF8Encoding(bom));
            return file with { StoragePath = relative };
        }).ToArray();
    }

    public static string StoredPath(Project project, ApplicationProfileFile file)
    {
        var parts = file.StoragePath?.Replace('\\', '/').Split('/');
        if (parts is null || parts.Length < 6 || parts[0] != ".todograph" || parts[1] != "launch" || parts[2] != "versions" ||
            !Guid.TryParseExact(parts[3], "N", out _) || parts[4] != "files" ||
            !string.Equals(string.Join('/', parts.Skip(5)), file.Path.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Некорректный сохранённый путь файла launch.");
        var path = Path.GetFullPath(Path.Combine(project.FullPath, file.StoragePath!));
        NoLinks(project.FullPath, path);
        return path;
    }

    public static bool SameContents(ApplicationProfileFile[]? first, ApplicationProfileFile[]? second) =>
        (first ?? []).OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).Select(file => (file.Path, file.Content))
            .SequenceEqual((second ?? []).OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).Select(file => (file.Path, file.Content)));

    internal static void NoLinks(string root, string target)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var path = Path.GetFullPath(target);
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Файл launch вне проекта.");
        while (!path.Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Ссылки в путях кандидата/пакета launch не поддерживаются.");
            path = Path.GetDirectoryName(path)!;
        }
    }
}
