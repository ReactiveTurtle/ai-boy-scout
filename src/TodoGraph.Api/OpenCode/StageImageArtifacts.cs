using TodoGraph.Domain.Processes;

namespace TodoGraph.Api.OpenCode;

public static class StageImageArtifacts
{
    public static ArtifactImage Read(string directory, string imagePath)
    {
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            var absolute = Path.IsPathFullyQualified(imagePath);
            if (Path.IsPathRooted(imagePath) && !absolute)
                throw new InvalidOperationException("Для внешнего изображения нужен полный абсолютный локальный путь.");
            var path = Path.GetFullPath(imagePath, root);
            var relative = Path.GetRelativePath(root, path);
            if (!absolute && (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar) || relative == "."))
                throw new InvalidOperationException("Относительный imagePath должен оставаться внутри рабочей директории; для внешнего файла укажите абсолютный путь.");
            // Check locality before touching the filesystem: do not open a UNC/device path or an alternate data stream.
            var volume = Path.GetPathRoot(path)!;
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ||
                OperatingSystem.IsWindows() && (volume.Length != 3 || volume[1] != ':' || path[volume.Length..].Contains(':')))
                throw new InvalidOperationException("imagePath должен указывать на обычный локальный файл, не сетевой путь, устройство или поток данных.");
            // Reject junctions/symlinks in the entire source path, including external-image ancestors.
            for (FileSystemInfo? item = new FileInfo(path); item is not null;
                 item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("imagePath не может проходить через symlink/junction.");
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.Device)) != 0)
                throw new InvalidOperationException("imagePath должен указывать на обычный файл изображения.");
            using var stream = File.OpenRead(path);
            if (stream.Length is <= 0 or > ArtifactImage.MaxBytes)
                throw new InvalidOperationException("Каждое изображение должно быть размером от 1 байта до 10 МБ.");
            var content = new byte[(int)stream.Length];
            stream.ReadExactly(content);
            if (stream.ReadByte() != -1) throw new InvalidOperationException("Изображение изменилось во время чтения.");
            return ArtifactImage.FromBytes(content);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new InvalidOperationException("Не удалось прочитать imagePath: нужен доступный локальный PNG, JPEG или WebP (до 10 МБ); для файла вне рабочей директории укажите абсолютный путь.", error);
        }
    }
}
