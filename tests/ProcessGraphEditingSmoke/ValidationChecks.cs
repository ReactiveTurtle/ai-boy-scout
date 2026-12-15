using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;

internal static class ValidationChecks
{
    public static async Task Run(string origin, Guid processId)
    {
        using var client = new HttpClient { BaseAddress = new Uri(origin) };
        var path = $"/api/processes/{processId}";
        var original = (await client.GetFromJsonAsync<JsonObject>(path))!;
        var source = original["sourceText"]!.GetValue<string>();
        var revision = original["definitionRevision"]!.GetValue<int>();
        var versions = await client.GetStringAsync(path + "/versions");
        async Task Check(string text, int expected, HttpStatusCode status)
        {
            using var response = await client.PostAsJsonAsync(path + "/source/validate", new { expectedRevision = expected, sourceText = text });
            if (response.StatusCode != status) throw new Exception($"Validate expected {status}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            if ((await client.GetFromJsonAsync<JsonObject>(path))!.ToJsonString() != original.ToJsonString()) throw new Exception("Read-only validation changed definition");
            if (await client.GetStringAsync(path + "/versions") != versions) throw new Exception("Read-only validation created a version");
        }
        await Check(source.Replace("# " + original["name"]!.GetValue<string>(), "# Проверяемый черновик"), revision, HttpStatusCode.NoContent);
        await Check(source, revision - 1, HttpStatusCode.Conflict);
        await Check("not a process", revision, HttpStatusCode.BadRequest);
        var definition = ProcessTextCodec.Read(source);
        var block = definition.Blocks[0];
        await Check(ProcessTextCodec.Write(definition with { Blocks = [block with { Stages = [block.Stages[0] with { Instructions = "" }, block.Stages[1]] }] }), revision, HttpStatusCode.BadRequest);
        await Check(ProcessTextCodec.Write(definition with { Blocks = [block with { Stages = [block.Stages[1]] }, new ProcessBlockDefinition(Guid.NewGuid(), [block.Stages[0]])] }), revision, HttpStatusCode.BadRequest);

        using var foreignResponse = await client.PostAsJsonAsync("/api/processes", new { name = "Чужой процесс для проверки идентификаторов", initialStageInstructions = "Отдельное определение." });
        foreignResponse.EnsureSuccessStatusCode();
        var foreign = (await foreignResponse.Content.ReadFromJsonAsync<JsonObject>())!;
        var foreignBlock = foreign["blocks"]![0]!;
        await Check(source.Replace(block.Id.ToString(), foreignBlock["id"]!.GetValue<string>())
            .Replace(block.Stages[0].Id.ToString(), foreignBlock["stages"]![0]!["id"]!.GetValue<string>()), revision, HttpStatusCode.BadRequest);
        using var missing = await client.PostAsJsonAsync($"/api/processes/{Guid.NewGuid()}/source/validate", new { expectedRevision = revision, sourceText = source });
        if (missing.StatusCode != HttpStatusCode.NotFound) throw new Exception("Unknown validation target must be 404");
        Console.WriteLine("PASS: read-only graph validation shares codec/domain/membership/identity checks; valid 204, invalid 400, stale 409, missing 404; definition and journal remain unchanged.");
    }
}
