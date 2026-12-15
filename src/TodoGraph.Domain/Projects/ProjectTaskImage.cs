using Common.Domain;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Domain.Projects;

public sealed class ProjectTaskImage : BaseEntity
{
    private ProjectTaskImage()
    {
        FileName = string.Empty;
        ContentType = string.Empty;
        Content = [];
    }

    private ProjectTaskImage(string fileName, string contentType, byte[] content)
    {
        FileName = Required(fileName, nameof(fileName));
        if (FileName.Length > 255)
            throw new ArgumentException("Image file name cannot exceed 255 characters.", nameof(fileName));
        if (contentType is not ("image/png" or "image/jpeg" or "image/webp"))
            throw new ArgumentException("ProjectTask images support PNG, JPEG, and WebP only.", nameof(contentType));
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length == 0 || content.Length > 10 * 1024 * 1024)
            throw new ArgumentException("ProjectTask images must be between 1 byte and 10 MB.", nameof(content));

        ContentType = contentType;
        Content = content.ToArray();
    }

    public string FileName { get; private set; }
    public string ContentType { get; private set; }
    public byte[] Content { get; private set; }
    public ArtifactRole? Role { get; private set; }

    public static ProjectTaskImage Create(string fileName, string contentType, byte[] content) =>
        new(fileName, contentType, content);

    private static string Required(string? value, string parameterName)
    {
        var normalized = value?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
            throw new ArgumentException("Image file name is required.", parameterName);
        return normalized;
    }
}
