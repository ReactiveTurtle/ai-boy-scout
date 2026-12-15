using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitChangesPlugin;

/// <summary>Owns durable storage admission and EF caches for exactly this private generation.</summary>
public sealed class RepositoryReviewPersistence : IDisposable
{
    public const string ImportId = "repository-review-v1";
    private const long MaximumImportBytes = 256L * 1024 * 1024;
    private readonly ServiceProvider ef;
    private FileStream? lease;
    public string FileName { get; }
    public bool Ready { get; private set; }
    public string? Error { get; private set; }
    public RepositoryReviewPersistence(IConfiguration configuration)
    {
        var database = Environment.GetEnvironmentVariable("TODO_GRAPH_DB");
        var data = string.IsNullOrWhiteSpace(database) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2") : Path.GetDirectoryName(Path.GetFullPath(database))!;
        var pluginData = configuration["Plugins:DataDirectory"] ?? Path.Combine(data, "plugins");
        var root = Path.GetFullPath(configuration["GitChanges:DataDirectory"] ?? Path.Combine(pluginData, "git-changes"));
        var replaceable = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory)) + Path.DirectorySeparatorChar;
        if ((root + Path.DirectorySeparatorChar).StartsWith(replaceable, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new IOException("Durable review data must be outside the replaceable application/package directory.");
        PluginGit.DemandPlain(root); Directory.CreateDirectory(root); PluginGit.DemandPlain(root);
        FileName = Path.Combine(root, "repository-reviews.sqlite"); PluginGit.DemandPlain(FileName);
        // A provider per generation prevents the shared EF service-provider/model cache from rooting private CLR types.
        ef = new ServiceCollection().AddEntityFrameworkSqlite().BuildServiceProvider();
    }
    public void Configure(DbContextOptionsBuilder options) => options.UseSqlite(new SqliteConnectionStringBuilder
        { DataSource = FileName, Pooling = false, ForeignKeys = true }.ToString()).UseInternalServiceProvider(ef);
    public RepositoryReviewDbContext Open()
    {
        var options = new DbContextOptionsBuilder<RepositoryReviewDbContext>(); Configure(options);
        return new(options.Options);
    }
    public void DemandReady()
    {
        if (!Ready) throw new IOException("Review ownership import is not ready. Source archive is intact; inspect the original import failure and retry the same configured store after recovery. " + Error);
    }
    public async Task InitializeAsync(IPluginImportSnapshots snapshots, CancellationToken token)
    {
        try
        {
            if (lease is not null) throw new IOException("Review initialization already owns this generation's store. Recovery requires a managed restart, not a second import attempt.");
            PluginGit.DemandPlain(FileName + ".owner.lock");
            lease = new(FileName + ".owner.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            await using var db = Open(); await db.Database.EnsureCreatedAsync(token);
            var info = await snapshots.DescribeAsync(ImportId, token)
                ?? throw new IOException("Required import snapshot 'repository-review-v1' is not assigned. Missing assignment is not an empty archive. Prepare/assign the frozen archive through the approved updater, or restore the existing import binding; no review data was discarded.");
            if (info.ImportId != ImportId || string.IsNullOrWhiteSpace(info.SourceId) || info.SourceId.Length > 256 ||
                info.Sha256 is not { Length: 64 } || !info.Sha256.All(Uri.IsHexDigit) || info.Bytes is <= 0 or > MaximumImportBytes)
                throw new IOException("Assigned review import metadata is invalid or exceeds the bounded import. No payload was imported; restore the correct updater assignment.");
            var marker = await db.ImportMarkers.AsNoTracking().SingleOrDefaultAsync(token);
            if (marker is not null)
            {
                if (marker.Id != 1 || string.IsNullOrEmpty(marker.SourceId) || marker.Digest is not { Length: 64 } || !marker.Digest.All(Uri.IsHexDigit) ||
                    marker.Comments < 0 || marker.Decisions < 0 || marker.Jobs < 0 || marker.Items < 0 || marker.SourceId != info.SourceId ||
                    !string.Equals(marker.Digest, info.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Invalid review import marker or this store belongs to another configured archive. Do not reimport or overwrite later plugin data; restore the correct store/archive binding.");
                Ready = true; return; // Metadata only on restart. Never read/reimport the payload after cutover.
            }
            if (await db.RepositoryReviewComments.AnyAsync(token) || await db.RepositoryReviewDecisions.AnyAsync(token) ||
                await db.RepositoryReviewJobs.AnyAsync(token) || await db.RepositoryReviewItems.AnyAsync(token))
                throw new IOException("Review data exists without a validated import marker. Automatic merge/reimport is forbidden.");
            var snapshot = await snapshots.ReadAsync(ImportId, token);
            if (snapshot.ImportId != ImportId || snapshot.SourceId != info.SourceId || snapshot.Json is null || snapshot.Json.Length > MaximumImportBytes ||
                !string.Equals(snapshot.Sha256, info.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Assigned review snapshot changed between metadata and payload read. Nothing was imported; recover the original updater assignment.");
            var bytes = Encoding.UTF8.GetBytes(snapshot.Json);
            if (bytes.LongLength != info.Bytes || bytes.LongLength > MaximumImportBytes ||
                !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), info.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Assigned review snapshot digest/byte count is invalid. Source was not changed and no partial import is allowed.");
            var rows = ReviewJson.Read<ReviewMigrationData>(snapshot.Json);
            Validate(rows);
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            db.RepositoryReviewComments.AddRange(rows.Comments); db.RepositoryReviewDecisions.AddRange(rows.Decisions);
            db.RepositoryReviewJobs.AddRange(rows.Jobs); db.RepositoryReviewItems.AddRange(rows.Items);
            await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
            foreach (var sequence in rows.Sequences)
            {
                // AUTOINCREMENT high-water marks matter even when the corresponding historical row was deleted.
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM sqlite_sequence WHERE name = {sequence.Name}", token);
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sqlite_sequence(name, seq) VALUES ({sequence.Name}, {sequence.Value})", token);
            }
            var imported = new ReviewMigrationData(await db.RepositoryReviewComments.AsNoTracking().OrderBy(x => x.Sequence).ToArrayAsync(token),
                await db.RepositoryReviewDecisions.AsNoTracking().OrderBy(x => x.ProjectId).ThenBy(x => x.RequestId).ToArrayAsync(token),
                await db.RepositoryReviewJobs.AsNoTracking().OrderBy(x => x.Sequence).ToArrayAsync(token),
                await db.RepositoryReviewItems.AsNoTracking().OrderBy(x => x.Sequence).ToArrayAsync(token), await ReadSequences(db, token));
            if (!JsonNode.DeepEquals(JsonNode.Parse(snapshot.Json), JsonNode.Parse(ReviewJson.Write(imported))))
                throw new IOException("Review import content/count/ID validation failed; transaction rolled back. Archive remains intact.");
            db.ImportMarkers.Add(new() { Id = 1, SourceId = snapshot.SourceId, Digest = snapshot.Sha256,
                Comments = rows.Comments.Length, Decisions = rows.Decisions.Length, Jobs = rows.Jobs.Length, Items = rows.Items.Length, ImportedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(token); await transaction.CommitAsync(token); Ready = true;
        }
        catch (Exception error) { Error = error.Message; throw; }
    }
    private static async Task<ReviewSequence[]> ReadSequences(RepositoryReviewDbContext db, CancellationToken token)
    {
        var result = new List<ReviewSequence>();
        foreach (var name in new[] { "repository_review_comments", "repository_review_jobs", "repository_review_items" })
        {
            var values = await db.Database.SqlQuery<long>($"SELECT seq AS Value FROM sqlite_sequence WHERE name = {name}").ToArrayAsync(token);
            result.Add(new(name, values.Single()));
        }
        return result.ToArray();
    }
    private static void Validate(ReviewMigrationData rows)
    {
        if (rows.Comments is null || rows.Decisions is null || rows.Jobs is null || rows.Items is null || rows.Sequences is null ||
            rows.Comments.Any(x => x.Sequence <= 0 || x.Id == Guid.Empty) || rows.Jobs.Any(x => x.Sequence <= 0 || x.Id == Guid.Empty) || rows.Items.Any(x => x.Sequence <= 0 || x.Id == Guid.Empty))
            throw new IOException("Incomplete legacy review snapshot; no partial import is allowed.");
        var tables = new[] { "repository_review_comments", "repository_review_jobs", "repository_review_items" };
        if (rows.Sequences.Length != 3 || !rows.Sequences.Select(x => x.Name).Order().SequenceEqual(tables.Order()) || rows.Sequences.Any(x => x.Value < 0))
            throw new IOException("Legacy sequence high-water marks are missing or invalid.");
        long Maximum(string table) => table switch { "repository_review_comments" => rows.Comments.Select(x => x.Sequence).DefaultIfEmpty().Max(),
            "repository_review_jobs" => rows.Jobs.Select(x => x.Sequence).DefaultIfEmpty().Max(), _ => rows.Items.Select(x => x.Sequence).DefaultIfEmpty().Max() };
        if (rows.Sequences.Any(x => x.Value < Maximum(x.Name))) throw new IOException("Legacy sequence high-water mark is below its stored IDs.");
        // Unknown phases are deliberately preserved as fences; never normalized to Pending/Queued.
    }
    public void Dispose() { Ready = false; lease?.Dispose(); ef.Dispose(); }
}

public sealed class RepositoryReviewStartup(RepositoryReviewPersistence persistence, IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        await persistence.InitializeAsync(scope.ServiceProvider.GetRequiredService<IPluginImportSnapshots>(), token);
    }
    public Task StopAsync(CancellationToken token) => Task.CompletedTask;
}
internal static class ReviewAdmission
{
    internal static async Task DemandAsync(IServiceProvider services, Guid projectId, CancellationToken token)
    {
        services.GetRequiredService<RepositoryReviewPersistence>().DemandReady();
        if (!services.GetRequiredService<IPluginProjectScope>().Allows("git-changes", projectId) ||
            (await services.GetRequiredService<IPluginProjectSettings>().DisabledAsync(projectId, token)).Contains("git-changes") ||
            !await services.GetRequiredService<IPluginProjectAvailability>().EnabledAsync("git-changes", projectId, token))
            throw new UnauthorizedAccessException("Diff source is disabled/unavailable for this project. Queue and historical data remain intact; enable the owner before continuing.");
    }
}
