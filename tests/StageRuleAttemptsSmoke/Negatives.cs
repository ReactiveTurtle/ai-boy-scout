using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

static class Negatives
{
    public static async Task RunAsync(Flow flow, Target target)
    {
        var request = await flow.RequestAsync(target);
        foreach (var field in new[] { "requestId", "expectedPlanHash", "expectedStateHash", "model", "variant", "files" })
        {
            var body = JsonNode.Parse(RuleReviewJson.Write(request))!.AsObject(); body.Remove(field);
            await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(target.Route + "/attempts", body), HttpStatusCode.BadRequest);
        }
        var extra = JsonNode.Parse(RuleReviewJson.Write(request))!.AsObject(); extra["checks"] = new JsonArray();
        await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(target.Route + "/attempts", extra), HttpStatusCode.BadRequest);
        foreach (var invalid in new[] { request with { RequestId = Guid.Empty }, request with { Model = " " }, request with { Variant = " " }, request with { Files = null! },
            request with { Files = [null!] }, request with { Files = [new("missing.txt", "invalid-hash")] },
            request with { Files = [new("a.txt", new string('a', 64)), new("A.txt", new string('a', 64))] },
            request with { Files = Enumerable.Range(0, 51).Select(i => new StageRuleSelectedFile(i + ".txt", new string('a', 64))).ToArray() } })
            await StatusAsync(await flow.PostAsync(target, invalid), HttpStatusCode.BadRequest);
        foreach (var path in new[] { "../outside", "C:/outside", "nested\\file", ".git/config", ".", "/absolute", ".. /outside", ".git./config", "file.txt " })
            await StatusAsync(await flow.PostAsync(target, request with { Files = [new(path, new string('a', 64))] }), HttpStatusCode.BadRequest);
        foreach (var path in new[] { ".env", "api-secret.txt", "cert.pem" })
        {
            await File.WriteAllTextAsync(Path.Combine(flow.DirectoryPath, path), "Do not import");
            await StatusAsync(await flow.PostAsync(target, request with { Files = [new(path, RuleReviewInputs.Hash("Do not import"))] }), HttpStatusCode.Conflict);
        }
        await StatusAsync(await flow.PostAsync(target, request with { Files = [new("absent.txt", new string('a', 64))] }), HttpStatusCode.Conflict);
        Directory.CreateDirectory(Path.Combine(flow.DirectoryPath, "folder"));
        await StatusAsync(await flow.PostAsync(target, request with { Files = [new("folder", new string('a', 64))] }), HttpStatusCode.Conflict);
        await File.WriteAllTextAsync(Path.Combine(flow.DirectoryPath, "binary.dat"), "a\0b");
        await StatusAsync(await flow.PostAsync(target, request with { Files = [new("binary.dat", RuleReviewInputs.Hash("a\0b"))] }), HttpStatusCode.Conflict);
        var big = new string('x', 1024 * 1024 + 1); await File.WriteAllTextAsync(Path.Combine(flow.DirectoryPath, "oversize.txt"), big);
        await StatusAsync(await flow.PostAsync(target, request with { Files = [new("oversize.txt", RuleReviewInputs.Hash(big))] }), HttpStatusCode.Conflict);
        await File.WriteAllBytesAsync(Path.Combine(flow.DirectoryPath, "invalid-utf8.txt"), [255, 255]);
        await StatusAsync(await flow.PostAsync(target, request with { Files = [new("invalid-utf8.txt", new string('a', 64))] }), HttpStatusCode.BadRequest);
        await flow.AbsentAsync(request.RequestId);

        // Real reparse points on this Windows host; neither a child path nor an ancestor of the selected root may redirect.
        var actual = Directory.CreateDirectory(Path.Combine(flow.DirectoryPath, "actual")).FullName;
        Directory.CreateDirectory(Path.Combine(actual, "inner")); await File.WriteAllTextAsync(Path.Combine(actual, "inner", "data.txt"), "Junction data");
        var link = Path.Combine(flow.DirectoryPath, "redirect");
        if (OperatingSystem.IsWindows())
        {
            var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{actual}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync(); Check(process.ExitCode == 0, "Cannot prepare junction fixture: " + await output + await error);
        }
        else Directory.CreateSymbolicLink(link, actual);
        await StatusAsync(await flow.PostAsync(target, request with { Files = [new("redirect/inner/data.txt", RuleReviewInputs.Hash("Junction data"))] }), HttpStatusCode.Conflict);
        await using (var scope = flow.Fixture.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Projects.SelectMany(project => project.Tasks).Where(task => task.Id == target.TaskId)
                .ExecuteUpdateAsync(update => update.SetProperty(task => task.WorktreePath, Path.Combine(link, "inner")));
        try
        {
            var redirected = await flow.RequestAsync(target, new StageRuleSelectedFile("data.txt", RuleReviewInputs.Hash("Junction data")));
            await StatusAsync(await flow.PostAsync(target, redirected), HttpStatusCode.Conflict); await flow.AbsentAsync(redirected.RequestId);
        }
        finally
        {
            await using var scope = flow.Fixture.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Projects.SelectMany(project => project.Tasks).Where(task => task.Id == target.TaskId)
                .ExecuteUpdateAsync(update => update.SetProperty(task => task.WorktreePath, (string?)null));
        }
        var sizeRequest = await flow.RequestAsync(target);
        var massive = new string('x', StageRuleCheckAttempts.MaxInputCharacters);
        await using (var scope = flow.Fixture.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ProcessArtifacts.Where(row => row.ProcessRunId == target.Run.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Content, massive));
        try { await StatusAsync(await flow.PostAsync(target, sizeRequest), HttpStatusCode.Conflict); await flow.AbsentAsync(sizeRequest.RequestId); }
        finally
        {
            await using var scope = flow.Fixture.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ProcessArtifacts.Where(row => row.ProcessRunId == target.Run.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Content, "# Original evidence"));
        }
    }
}
