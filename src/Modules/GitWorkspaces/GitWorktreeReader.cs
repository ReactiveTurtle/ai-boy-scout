using ModuleContracts.GitWorkspaces;

namespace GitWorkspaces;

internal sealed class GitWorktreeReader(GitStatusReader status, GitDiffReader diff) : IGitWorktreeReader, IGitParentDiffReader, IGitFileContextReader, IGitReviewFileReader
{
    public Task<GitStatusSnapshot> ReadStatusAsync(string repositoryPath, string directory, string? baseBranch, bool fetchOrigin, CancellationToken token) =>
        status.ReadWorktreeAsync(repositoryPath, directory, baseBranch, fetchOrigin, token);

    public async Task<GitDiffSnapshot> ReadDiffAsync(string repositoryPath, string directory, string? baseBranch, bool fetchOrigin, CancellationToken token) =>
        await diff.ReadSnapshotAsync(await status.ReadWorktreeAsync(repositoryPath, directory, baseBranch, fetchOrigin, token), fetchOrigin, token);

    public async Task<GitDiffSnapshot> ReadChangesAsync(string repositoryPath, string directory, string comparison, CancellationToken token)
    {
        if (comparison is not ("Staged" or "Unstaged")) throw new ArgumentException("Comparison должен быть Staged или Unstaged.");
        return await diff.ReadSnapshotAsync(await status.ReadWorktreeAsync(repositoryPath, directory, null, false, token), false, token, comparison);
    }

    public async Task<GitDiffSnapshot> ReadParentChangesAsync(string repositoryPath, string directory, CancellationToken token) =>
        await diff.ReadSnapshotAsync(await status.ReadWorktreeAsync(repositoryPath, directory, null, false, token), false, token, "Parent");

    public async Task<GitDiffSnapshot> ReadAsync(string repositoryPath, string directory, string comparison, string fileId,
        GitDiffVersion expectedVersion, int? contextLines, CancellationToken token)
    {
        if (comparison is not ("Parent" or "Staged" or "Unstaged") || string.IsNullOrWhiteSpace(fileId) || fileId.Length > 32768 ||
            expectedVersion is not { Kind: "ContentFingerprint" or "MetadataOnly", Id.Length: 67 } || contextLines is < 3 or > 1_000_000)
            throw new ArgumentException("Укажите comparison и точную версию выбранного файла.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        async Task<GitDiffSnapshot> Capture() => await diff.ReadSnapshotAsync(
            await status.ReadWorktreeAsync(repositoryPath, directory, null, false, ct), false, ct, comparison, fileId);
        GitDiffFile Demand(GitDiffSnapshot snapshot)
        {
            var file = snapshot.State == "Ready" ? snapshot.Files.SingleOrDefault(x => x.Id == fileId) : null;
            if (snapshot.Version is null || file?.Version != expectedVersion)
                throw new GitFileContextChangedException("Diff, файл или его версия изменились. Перечитайте Diff и заново выберите адрес замечания.");
            return file;
        }
        var before = await Capture(); var selected = Demand(before);
        if (contextLines is not > 3) return before;
        if (selected.Kind != "Text" || selected.Patch is null || expectedVersion.Kind != "ContentFingerprint")
            throw new InvalidOperationException("Для этого файла нет доступного текстового контекста.");
        var expanded = await diff.ExpandContextAsync(directory, before, selected, contextLines.Value, ct);
        Demand(await Capture());
        return before with { Files = [selected with { Patch = expanded.Patch }] };
    }

    public async Task<GitFileContext> ReadAsync(string repositoryPath, string directory, string comparison, string fileId, GitDiffVersion expectedVersion, int contextLines, CancellationToken token)
    {
        if (comparison is not ("Parent" or "Staged" or "Unstaged") || string.IsNullOrWhiteSpace(fileId) || fileId.Length > 32768 ||
            expectedVersion is not { Kind: "ContentFingerprint", Id.Length: 67 } || contextLines is < 3 or > 1_000_000)
            throw new ArgumentException("Укажите comparison, точный файл/версию и число строк контекста от3до1000000.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        async Task<GitDiffSnapshot> Snapshot() => comparison == "Parent" ? await ReadParentChangesAsync(repositoryPath, directory, ct)
            : await ReadChangesAsync(repositoryPath, directory, comparison, ct);
        var before = await Snapshot();
        var file = before.State == "Ready" ? before.Files.SingleOrDefault(x => x.Id == fileId) : null;
        if (file?.Version != expectedVersion) throw new GitFileContextChangedException("Версия файла или база сравнения изменились. Перечитайте группы; прежний контекст не подставлен.");
        if (file.Kind != "Text" || file.Patch is null) throw new InvalidOperationException("Для этого файла нет доступного текстового контекста.");
        var result = await diff.ExpandContextAsync(directory, before, file, contextLines, ct);
        var after = await Snapshot();
        if (after.State != "Ready" || after.Files.SingleOrDefault(x => x.Id == fileId)?.Version != expectedVersion)
            throw new GitFileContextChangedException("Файл изменился во время подгрузки. Разные версии не смешиваются; перечитайте группы.");
        return result;
    }

}
