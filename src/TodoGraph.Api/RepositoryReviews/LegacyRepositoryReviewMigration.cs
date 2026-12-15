using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.RepositoryReviews;

/// <summary>Retired host tables are an archive, never a fallback writer or current read API.
/// Offline updater exporter only. Never register as a runtime plugin capability.</summary>
public sealed class LegacyRepositoryReviewMigration(TodoGraphDbContext host)
{
    public Task<string> SourceIdAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var configured = new SqliteConnectionStringBuilder(host.Database.GetConnectionString());
        if (string.IsNullOrWhiteSpace(configured.DataSource) || configured.DataSource == ":memory:") throw new IOException("Legacy review archive must be an explicit persisted SQLite database.");
        var source = Path.GetFullPath(configured.DataSource);
        return Task.FromResult("sqlite-sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? source.ToUpperInvariant() : source))));
    }
    public async Task<LegacyRepositoryReviewSnapshot> ExportAsync(CancellationToken token)
    {
        var configured = new SqliteConnectionStringBuilder(host.Database.GetConnectionString());
        if (string.IsNullOrWhiteSpace(configured.DataSource) || configured.DataSource == ":memory:") throw new IOException("Legacy review archive must be an explicit persisted SQLite database.");
        var source = Path.GetFullPath(configured.DataSource);
        if (!File.Exists(source)) throw new IOException("Legacy database is missing; this is not an empty review archive.");
        configured.Mode = SqliteOpenMode.ReadOnly; configured.Pooling = false;
        await using var db = new TodoGraphDbContext(new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite(configured.ToString()).Options);
        await db.Database.OpenConnectionAsync(token);
        // Deferred read transaction: EF's normal SQLite BEGIN IMMEDIATE is a writer
        // admission and must not be used on the explicitly read-only archive connection.
        await using var transaction = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true);
        await using var attached = await db.Database.UseTransactionAsync(transaction, token);
        // Conservative serialized upper bound BEFORE materializing archive strings. A huge
        // table/row must fail explicitly, not exhaust memory before the 256 MiB final check.
        var estimatedBytes = await db.Database.SqlQueryRaw<long>("""
            SELECT
            (SELECT COUNT(*) * 4096 + coalesce(SUM(
                length(CAST(coalesce("Scope", '') AS BLOB)) + length(CAST(coalesce("RepositoryPath", '') AS BLOB)) +
                length(CAST(coalesce("Directory", '') AS BLOB)) + length(CAST(coalesce("RequestJson", '') AS BLOB)) +
                length(CAST(coalesce("Text", '') AS BLOB)) + length(CAST(coalesce("TargetJson", '') AS BLOB)) +
                length(CAST(coalesce("Patch", '') AS BLOB))), 0) * 6 FROM "repository_review_comments") +
            (SELECT COUNT(*) * 4096 FROM "repository_review_decisions") +
            (SELECT COUNT(*) * 4096 + coalesce(SUM(
                length(CAST(coalesce("RequestJson", '') AS BLOB)) + length(CAST(coalesce("Scope", '') AS BLOB)) +
                length(CAST(coalesce("ActiveScope", '') AS BLOB)) + length(CAST(coalesce("Directory", '') AS BLOB)) +
                length(CAST(coalesce("Model", '') AS BLOB)) + length(CAST(coalesce("Variant", '') AS BLOB)) +
                length(CAST(coalesce("Status", '') AS BLOB)) + length(CAST(coalesce("LeaseOwner", '') AS BLOB))), 0) * 6 FROM "repository_review_jobs") +
            (SELECT COUNT(*) * 4096 + coalesce(SUM(
                length(CAST(coalesce("ContextJson", '') AS BLOB)) + length(CAST(coalesce("Status", '') AS BLOB)) +
                length(CAST(coalesce("Reply", '') AS BLOB)) + length(CAST(coalesce("Error", '') AS BLOB))), 0) * 6 FROM "repository_review_items") AS Value
            """).SingleAsync(token);
        if (estimatedBytes > 256 * 1024 * 1024) throw new IOException("Legacy review archive exceeds the conservative bounded export budget. No rows were truncated or modified; arrange an explicit larger migration.");
        const int maximumRows = 1_000_000;
        async Task<T[]> Bounded<T>(IQueryable<T> query) where T : class
        {
            var rows = await query.Take(maximumRows + 1).ToArrayAsync(token);
            if (rows.Length > maximumRows) throw new IOException("Legacy review archive exceeds the bounded export. No truncated/empty import is allowed; retain archive and arrange an explicit larger migration.");
            return rows;
        }
        var comments = await Bounded(db.RepositoryReviewComments.AsNoTracking().OrderBy(x => x.Sequence));
        var decisions = await Bounded(db.RepositoryReviewDecisions.AsNoTracking().OrderBy(x => x.ProjectId).ThenBy(x => x.RequestId));
        var jobs = await Bounded(db.RepositoryReviewJobs.AsNoTracking().OrderBy(x => x.Sequence));
        var items = await Bounded(db.RepositoryReviewItems.AsNoTracking().OrderBy(x => x.Sequence));
        var sequences = new List<ArchiveSequence>();
        foreach (var name in new[] { "repository_review_comments", "repository_review_jobs", "repository_review_items" })
        {
            var values = await db.Database.SqlQuery<long>($"SELECT seq AS Value FROM sqlite_sequence WHERE name = {name}").ToArrayAsync(token);
            sequences.Add(new(name, values.SingleOrDefault()));
        }
        var json = JsonSerializer.Serialize(new ArchiveData(comments, decisions, jobs, items, sequences.ToArray()), ReviewJson.Options);
        if (Encoding.UTF8.GetByteCount(json) > 256 * 1024 * 1024) throw new IOException("Legacy review archive exceeds 256 MiB. It was not truncated or modified; use an explicitly reviewed larger migration.");
        await transaction.CommitAsync(token);
        var sourceId = await SourceIdAsync(token);
        return new(sourceId, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))), json);
    }
    private sealed record ArchiveData(RepositoryReviewCommentRecord[] Comments, RepositoryReviewDecisionRecord[] Decisions,
        RepositoryReviewJobRecord[] Jobs, RepositoryReviewItemRecord[] Items, ArchiveSequence[] Sequences);
    private sealed record ArchiveSequence(string Name, long Value);
}

public sealed record LegacyRepositoryReviewSnapshot(string SourceId, string Sha256, string Json);
