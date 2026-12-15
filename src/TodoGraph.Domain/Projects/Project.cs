using Common.Domain;

namespace TodoGraph.Domain.Projects;

/// <summary>A workspace aggregate root whose identity is independent of its display name.</summary>
public sealed class Project : AggregateRoot
{
    private readonly List<ProjectTask> tasks = [];
    private string fullPath = string.Empty;

    private Project(string name, string fullPath)
    {
        Name = NormalizeName(name);
        FullPath = ValidateFullPath(fullPath);
    }

    public string Name { get; private set; } = string.Empty;
    // EF can populate the backing field from legacy rows containing duplicate separators.
    public string FullPath { get => Path.GetFullPath(fullPath); private set => fullPath = value; }
    public IReadOnlyCollection<ProjectTask> Tasks => tasks.AsReadOnly();

    public static Project Create(string name, string fullPath) => new(name, fullPath);

    public ProjectTask CreateTask(string description, IReadOnlyList<ProjectTaskImage> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        var task = new ProjectTask(description);
        foreach (var image in images) task.AddImage(image);
        tasks.Add(task);
        return task;
    }

    private static string NormalizeName(string? name)
    {
        var normalized = name?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
            throw new ArgumentException("Project name is required.", nameof(name));
        return normalized;
    }

    private static string ValidateFullPath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !Path.IsPathFullyQualified(fullPath))
            throw new ArgumentException("Project full path must be an absolute path.", nameof(fullPath));
        return Path.GetFullPath(fullPath);
    }
}
