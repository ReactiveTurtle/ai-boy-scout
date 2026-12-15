namespace TodoGraph.Domain.Processes;

/// <summary>A copied raster image, independent of its original working directory.</summary>
public sealed record ArtifactImage(string ContentType, string Base64)
{
    public const int MaxBytes = 10 * 1024 * 1024;

    public static ArtifactImage FromBytes(byte[] content)
    {
        if (content.Length == 0 || content.Length > MaxBytes)
            throw new ArgumentException("Изображение должно быть размером от 1 байта до 10 МБ.");
        return new(DetectType(content), Convert.ToBase64String(content));
    }

    private static string DetectType(ReadOnlySpan<byte> content) => content switch
        {
            var bytes when bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) => "image/png",
            var bytes when bytes.StartsWith(new byte[] { 255, 216, 255 }) => "image/jpeg",
            var bytes when bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8) => "image/webp",
            _ => throw new ArgumentException("Поддерживаются только изображения PNG, JPEG и WebP."),
        };

    public byte[] ReadValidated()
    {
        if (Base64.Length > (MaxBytes + 2) / 3 * 4) throw new ArgumentException("Изображение превышает 10 МБ.");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(Base64); }
        catch (FormatException error) { throw new ArgumentException("Некорректное содержимое изображения.", error); }
        if (bytes.Length == 0 || bytes.Length > MaxBytes || DetectType(bytes) != ContentType)
            throw new ArgumentException("Тип или размер изображения не соответствует содержимому.");
        return bytes;
    }
}
