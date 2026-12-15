using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;

if (args.Length != 1) throw new ArgumentException("Supply an approved temporary directory.");
var root = Directory.CreateDirectory(Path.Combine(args[0], "rule-review-storage-" + Guid.NewGuid().ToString("N"))).FullName;
var options = new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite("Data Source=" + Path.Combine(root, "test.db")).Options;
var project = Project.Create("Rule review fixture", root);
var task = project.CreateTask("Disposable review fixture", []);
Guid setId;
await using (var db = new TodoGraphDbContext(options))
{
    await db.Database.MigrateAsync();
    db.Projects.Add(project); await db.SaveChangesAsync();
    var store = new RuleReviewRepository(db);
    var rules = new[] { new ProjectReviewRule("A", "Check A", "AGENTS.md", "A", RuleVerificationKind.Source), new ProjectReviewRule("B", "Check B", "AGENTS.md", "B", RuleVerificationKind.Source) };
    var sources = new[] { new RuleSource("AGENTS.md", "A B", "source-hash") };
    var set = await store.ApproveAsync(project.Id, 0, rules, sources, false, CancellationToken.None); setId = set.Id;
    db.TaskRuleReviews.Add(new() { ProjectId = project.Id, TaskId = task.Id, RuleSetId = setId, BindingJson = "{}" });
    await db.SaveChangesAsync();
    var input = new ReviewInputSnapshot(root, "base", "fingerprint", [new("after/example.cs", "code", "hash")], "fixture/checker", null, ProjectReviewRules.CheckerContractVersion);
    var generation = await store.PublishAsync(task.Id, Guid.NewGuid(), 0, input, CancellationToken.None);
    var assignments = RuleReviewJson.Read<RuleCheckAssignment[]>(generation.AssignmentsJson);
    Check(assignments.Length == 2 && assignments.Select(x => x.RuleId).Order().SequenceEqual(new[] { "A", "B" }), "R01: Incomplete assignments.");
    Check(await db.RuleReviewAttempts.CountAsync() == 2, "R03: Attempts not created atomically.");
    var report = new RuleCheckReport("A", assignments.Single(x => x.RuleId == "A").AttemptId, RuleCheckOutcome.NoViolation,
        "Actual fixture observation", [new("after/example.cs", 0, 4)], []);
    await store.SaveReportAsync(generation.Id, report, CancellationToken.None);
    await store.SaveReportAsync(generation.Id, report, CancellationToken.None);
    try { await store.SaveReportAsync(generation.Id, report with { Summary = "Changed" }, CancellationToken.None); throw new Exception("R05: Conflicting identity accepted."); }
    catch (InvalidOperationException) { }
    try { await store.PublishAsync(task.Id, Guid.NewGuid(), 0, input, CancellationToken.None); throw new Exception("Stale requirement revision accepted."); }
    catch (InvalidOperationException) { }
    Check(await db.RuleReviewGenerations.CountAsync() == 1, "R03: Failed publication left a partial generation.");
    await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fixture_fail_rule_attempt BEFORE INSERT ON rule_review_attempts WHEN NEW.RuleId = 'B' BEGIN SELECT RAISE(ABORT, 'fixture mid-publication failure'); END;");
    try { await store.PublishAsync(task.Id, Guid.NewGuid(), 1, input with { Fingerprint = "new-inputs" }, CancellationToken.None); throw new Exception("Mid-publication fault was not exercised."); }
    catch (DbUpdateException error) when (error.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 }) { }
    Check(await db.RuleReviewGenerations.CountAsync() == 1 && await db.RuleReviewAttempts.CountAsync() == 2, "R03: Mid-publication rollback left a partial plan/attempt.");
    Check((await db.TaskRuleReviews.AsNoTracking().SingleAsync()).CurrentGenerationId == generation.Id, "R03: Failed publication changed authoritative generation.");
    Check((await db.RuleReviewAttempts.AsNoTracking().SingleAsync(x => x.RuleId == "B")).Phase == "Queued", "R03: Failed publication superseded authoritative pending work.");
}
await using (var db = new TodoGraphDbContext(options))
{
    var generation = await db.RuleReviewGenerations.SingleAsync();
    Check(RuleReviewJson.Read<RuleCheckReport[]>(generation.ReportsJson).Length == 1, "Restart lost saved report.");
    Check((await db.ProjectRuleSets.SingleAsync()).Id == setId, "Restart lost accepted source version.");
    Check(await db.RuleReviewAttempts.CountAsync() == 2, "Restart lost pending work.");
    Check(!db.Database.HasPendingModelChanges(), "Migration snapshot differs from EF model.");
    db.TaskRuleReviews.Add(new() { TaskId = Guid.NewGuid(), ProjectId = project.Id, RuleSetId = setId, BindingJson = "{}" });
    try { await db.SaveChangesAsync(); throw new Exception("Database-only owned task FK was not enforced."); }
    catch (DbUpdateException error) when (error.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 }) { }
}
Console.WriteLine("PASS: migrations; owned task FK; full atomic generation; persisted pending/report; idempotent result; conflicting payload; stale publication rollback. Fixture: " + root);
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
