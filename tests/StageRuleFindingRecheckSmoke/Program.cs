using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "stage-rule-finding-recheck", Guid.NewGuid().ToString("N"))).FullName;
var probe = new Probe(); var flow = new Flow(root, await Probe.StartAsync(Path.Combine(root, "test.db"), probe)); await flow.InitAsync(); var claims = new Claims(flow, probe);
var files = Enumerable.Range(1, 23).Select(i => new { Path = "fix-" + i + ".txt", Text = i == 1 ? new string('ж', 19998) + "😀" : "Pinned fresh correction " + i }).ToArray();
foreach (var file in files) await File.WriteAllTextAsync(Path.Combine(flow.DirectoryPath, file.Path), file.Text);
var item = await claims.NewAsync(files.Select(file => new StageRuleSelectedFile(file.Path, RuleReviewInputs.Hash(file.Text))).ToArray());
var claim = RuleReviewJson.Read<StageRuleFixClaimView>(await BodyAsync(await claims.PostAsync(item, Claims.Request(item, 0))));
async Task<StageRuleFindingRecheckInputs?> Read(ClaimCase subject, Guid claimId)
{
    await using var scope = flow.Fixture.Services.CreateAsyncScope(); return await scope.ServiceProvider.GetRequiredService<StageRuleFindingRecheckMaterials>().ReadAsync(flow.ProjectId,
        subject.Source.Target.TaskId, subject.Source.Target.Run.Id, subject.Source.Target.Run.CurrentStageExecutionId!.Value, subject.Source.Round.Id,
        subject.Source.Receipt.AttemptId, subject.FindingId, claimId, default);
}
async Task Demand(StageRuleFindingRecheckInputs input, CancellationToken token)
{
    await using var scope = flow.Fixture.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<StageRuleFindingRecheckMaterials>().DemandCurrentAsync(input, token);
}
async Task Denied(StageRuleFindingRecheckInputs input)
{
    try { await Demand(input, default); throw new Exception("Inactive recheck allowed."); }
    catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException or InvalidDataException or IOException) { }
}
var before = await claims.OtherStateAsync(); var claimBefore = await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url)); var creates = probe.Creates; var sends = probe.Sends;
var input = await Read(item, claim.Id) ?? throw new Exception("Missing recheck context."); Check(input.Finding.Id == item.FindingId && input.Source.AttemptId == item.Source.Receipt.AttemptId && input.Claim.TargetRoundId == item.Target.Id, "Lost exact source/claim/target identity.");
Check(input.Requirement.VerificationKind is null && input.SourceInputs.Files.Length == 0 && input.TargetInputs.Files.Length == 23, "Invented own kind or lost packages.");
var assignment = new StageRuleFindingRecheckAssignment(Guid.NewGuid(), input); var material = OpenCodeStageRuleFindingRechecker.Files(assignment);
Check(material.Length == 26 && material.Select(file => file.Path).Distinct().Count() == material.Length && material.All(file => file.Sha256 == RuleReviewInputs.Hash(file.Content)), "Virtual material aliases/hash mismatch.");
Check(!material[0].Content.Contains(item.Source.Receipt.Report!.Findings[1].Id.ToString(), StringComparison.OrdinalIgnoreCase), "Copied unrelated finding into recheck focus.");
await Demand(input, default); DomainCases.Run(assignment);
await NativeChecks.RunAsync(assignment, token => Demand(input, token));
Check(before == await claims.OtherStateAsync() && claimBefore == await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url)) && creates == probe.Creates && sends == probe.Sends, "Readonly materials/native recheck wrote task/review state or dispatched ordinary work.");
Check(await Read(item, Guid.NewGuid()) is null && await Read(item with { Source = item.Source with { Target = item.Source.Target with { TaskId = Guid.NewGuid() } } }, claim.Id) is null, "Foreign claim/task read accepted.");

// Original source files are read only from the saved edition, never from the deleted live path.
var sourcePath = Path.Combine(flow.DirectoryPath, "source-only.txt"); await File.WriteAllTextAsync(sourcePath, "Original source edition");
var historicalSource = await claims.Reports.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.Violation, false, new StageRuleSelectedFile("source-only.txt", RuleReviewInputs.Hash("Original source edition")));
var historicalFinding = historicalSource.Receipt.Report!.Findings[0].Id;
await BodyAsync(await claims.Reports.PostAsync(historicalSource, Context.Request(historicalSource, 0, historicalFinding, "NeedsFix"))); File.Delete(sourcePath);
var historicalCase = new ClaimCase(historicalSource, await claims.TargetAsync(historicalSource.Target), historicalFinding);
var historicalClaim = RuleReviewJson.Read<StageRuleFixClaimView>(await BodyAsync(await claims.PostAsync(historicalCase, Claims.Request(historicalCase, 0))));
var historicalInput = (await Read(historicalCase, historicalClaim.Id))!; await Demand(historicalInput, default);
Check(OpenCodeStageRuleFindingRechecker.Files(new(Guid.NewGuid(), historicalInput)).Single(file => file.Path == "source/files/source-only.txt").Content == "Original source edition", "Source edition was lost or read live.");

// In-memory material tampering is detected before native tools can expose altered bytes.
var original = input.TargetInputs.Files[0]; input.TargetInputs.Files[0] = original with { Content = "altered" };
try { try { OpenCodeStageRuleFindingRechecker.Files(assignment); throw new Exception("Mutated input accepted."); } catch (InvalidDataException) { } }
finally { input.TargetInputs.Files[0] = original; }
await Demand(input, default);
await BodyAsync(await claims.PostAsync(item, Claims.Request(item, 1) with { Description = "A later claim edition" })); await Denied(input);
var latestClaim = (await claims.ReadAsync(item)).History.Last(); var latestInput = (await Read(item, latestClaim.Id))!;
Check((await Read(item, claim.Id))!.InputsSha256 == input.InputsSha256 && latestInput.InputsSha256 != input.InputsSha256, "Historical hash changed or new claim shared identity.");
await Demand(latestInput, default);
var targetFile = Path.Combine(flow.DirectoryPath, "fix-1.txt"); File.Delete(targetFile); await Denied(latestInput);
Check((await Read(item, latestClaim.Id))!.InputsSha256 == latestInput.InputsSha256, "Historical material read required live file.");
await File.WriteAllTextAsync(targetFile, files[0].Text); await Demand(latestInput, default);
await flow.EditTaskAsync(item.Source.Target); await Denied(latestInput);
var newTarget = item with { Target = await claims.TargetAsync(item.Source.Target) }; // Different current target, source/claim stays historical.
await Denied(latestInput); Check((await Read(item, claim.Id))!.InputsSha256 == input.InputsSha256, "Target switch changed historical projection.");

// Source/claim/target corruption remains fail-closed, not a usable partial context.
string savedRequest;
await using (var scope = flow.Fixture.Services.CreateAsyncScope()) savedRequest = (await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleFixClaims.AsNoTracking().SingleAsync(row => row.Id == claim.Id)).RequestJson;
await using (var scope = flow.Fixture.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleFixClaims.Where(row => row.Id == claim.Id)
    .ExecuteUpdateAsync(update => update.SetProperty(row => row.RequestJson, "corrupt"));
try { try { await Read(item, claim.Id); throw new Exception("Corrupt claim context accepted."); } catch (InvalidDataException) { } }
finally
{
    await using var scope = flow.Fixture.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleFixClaims.Where(row => row.Id == claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.RequestJson, savedRequest));
}
var stopped = await claims.NewAsync(); var stoppedClaim = RuleReviewJson.Read<StageRuleFixClaimView>(await BodyAsync(await claims.PostAsync(stopped, Claims.Request(stopped, 0))));
var stoppedInput = (await Read(stopped, stoppedClaim.Id))!; await flow.StopAsync(stopped.Source.Target); await Denied(stoppedInput);
(await flow.Fixture.Http.PostAsJsonAsync(flow.RunUrl(stopped.Source.Target.TaskId) + "/switch", new SwitchProcessRunRequest(stopped.Source.Target.Run.Id, flow.OtherProcessId), Json)).EnsureSuccessStatusCode();
await Denied(stoppedInput); Check((await Read(stopped, stoppedClaim.Id))!.InputsSha256 == stoppedInput.InputsSha256, "Switch lost historical recheck input.");
var archived = await claims.NewAsync(); var archivedClaim = RuleReviewJson.Read<StageRuleFixClaimView>(await BodyAsync(await claims.PostAsync(archived, Claims.Request(archived, 0))));
var archivedInput = (await Read(archived, archivedClaim.Id))!;
await using (var scope = flow.Fixture.Services.CreateAsyncScope())
{
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); (await projects.GetByIdAsync(flow.ProjectId, default))!.Tasks.Single(task => task.Id == archived.Source.Target.TaskId).Archive(); await projects.SaveChangesAsync(default);
}
await Denied(archivedInput);
var pending = await claims.NewAsync(); var pendingClaim = RuleReviewJson.Read<StageRuleFixClaimView>(await BodyAsync(await claims.PostAsync(pending, Claims.Request(pending, 0))));
var pendingInput = (await Read(pending, pendingClaim.Id))!;
await using (var scope = flow.Fixture.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); db.TaskSupplements.Add(new() { ProjectId = flow.ProjectId, TaskId = pending.Source.Target.TaskId,
        RunId = pending.Source.Target.Run.Id, RequestId = Guid.NewGuid(), TurnId = Guid.NewGuid(), Text = "Unprocessed new input", CreatedAt = DateTimeOffset.UtcNow, BlocksExecution = true }); await db.SaveChangesAsync();
}
await Denied(pendingInput);
await File.WriteAllTextAsync(Path.Combine(root, "pinned-context.json"), RuleReviewJson.Write(input));
var pinnedHash = input.InputsSha256; await flow.Fixture.DisposeAsync(); flow.Fixture = await Probe.StartAsync(flow.Database, probe);
Check((await Read(item, claim.Id))!.InputsSha256 == pinnedHash, "Restart changed pinned recheck context.");
await flow.Fixture.DisposeAsync();
Console.WriteLine("PASS: readonly exact finding recheck SQLite assembly; source/target namespaces and stable hashes; current/latest/NeedsFix/fresh guards; parser and real authenticated HTTP/WebSocket adapter; immutable history/restart/no live source reads; no durable dispatch/result/closure/gate/model pilot. Evidence: " + root);
