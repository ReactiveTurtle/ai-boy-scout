using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Domain.Processes;

internal static class PromptImageInstructionsCheck
{
    public static async Task RunPublishedAsync(string directory, string assemblyPath)
    {
        // Exercise the published implementation, not the test project's referenced Debug assembly.
        var assembly = System.Reflection.Assembly.LoadFile(Path.GetFullPath(assemblyPath));
        var clientType = assembly.GetType("TodoGraph.Api.OpenCode.OpenCodeSessionClient", throwOnError: true)!;
        var optionsType = assembly.GetType("TodoGraph.Api.OpenCode.OpenCodeServerOptions", throwOnError: true)!;
        var wrapper = Activator.CreateInstance(typeof(OptionsWrapper<>).MakeGenericType(optionsType), Activator.CreateInstance(optionsType))!;
        var externalPath = Path.Combine(Path.GetDirectoryName(directory)!, "published-external.png");
        var original = await File.ReadAllBytesAsync(Path.Combine(directory, "screen.png"));
        await File.WriteAllBytesAsync(externalPath, original);
        using var wire = new PromptWire(externalPath);
        using var http = new HttpClient(wire);
        var client = Activator.CreateInstance(clientType, http, wrapper)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var pending = (Task)clientType.GetMethod("PromptStageAsync")!.Invoke(client,
            ["ses_published_image_prompt", directory, Guid.NewGuid(), "fixture/model", null, "Preserve permissions.",
                "Show the existing screenshot.", "Current working directory: " + directory, null, timeout.Token])!;
        await pending;
        var result = pending.GetType().GetProperty("Result")!.GetValue(pending)!;
        var artifacts = (System.Collections.IEnumerable)result.GetType().GetProperty("Artifacts")!.GetValue(result)!;
        var image = artifacts.Cast<object>().Single().GetType().GetProperty("Image")!.GetValue(artifacts.Cast<object>().Single())!;
        var stored = (string)image.GetType().GetProperty("Base64")!.GetValue(image)!;
        Check(File.Exists(externalPath) && !File.Exists(Path.Combine(directory, "published-external.png")), "Published import moved/staged the source.");
        File.Delete(externalPath);
        Check(Convert.FromBase64String(stored).SequenceEqual(original), "Published external import did not preserve copied image bytes.");
        Check(wire.Systems.Count == 1, "Published implementation did not finish with one work prompt.");
        AssertInstructions(wire.Systems.Single());
        using var live = new HttpClient();
        using var response = await live.GetAsync("http://127.0.0.1:5207/api/processes", timeout.Token);
        response.EnsureSuccessStatusCode();
        Console.WriteLine("PASS: published module sends image instructions before work and copies external image bytes without worktree staging; installed API responds. No real task or native model was called.");
    }

    public static async Task RunAsync(string directory, ProcessRun run)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var executionId = run.CurrentStageExecutionId!.Value;
        using var wire = new PromptWire();
        using var http = new HttpClient(wire);
        var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
        var result = await client.PromptStageAsync("ses_image_prompt", directory, executionId, "fixture/model", null,
            "Preserve permissions.", "Show the existing screenshot without repeating the checks.", "Current working directory: " + directory, null, timeout.Token);
        Check(wire.Systems.Count == 1 && wire.Ids.Single() == OpenCodeSessionClient.StageWorkMessageId(executionId, null),
            "Expected one working prompt before result formatting.");
        AssertInstructions(wire.Systems.Single());
        Check(result.Artifacts.Single().Image?.ContentType == "image/png" && result.UserPrompt is not null,
            "Working result did not preserve the image together with its review question.");

        wire.Clear();
        await client.PromptStageAsync("ses_image_prompt", directory, executionId, "fixture/model", null,
            "Preserve permissions.", "Continue the same Stage after the user's clarification.", "Current working directory: " + directory, 17, timeout.Token);
        AssertInstructions(wire.Systems.Single());
        Check(wire.Ids.Single() == OpenCodeSessionClient.StageWorkMessageId(executionId, 17), "Continuation restarted the Stage instead of delivering current instructions.");

        wire.Clear();
        var formatted = await client.RequestStageResultAsync("ses_image_prompt", directory, executionId, "fixture/model", null,
            "Preserve permissions.", "Current working directory: " + directory, null, timeout.Token);
        AssertInstructions(wire.Systems.Single());
        Check(wire.Systems.Single().Contains("This turn is formatting only", StringComparison.Ordinal) && formatted.Artifacts.Single().Image is not null,
            "Adding preparation instructions removed the formatting-only boundary or image parsing.");
        Console.WriteLine("PASS: first work, same-chat continuation and formatting carry freshness/classification policy before use; formatting remains tool-free.");
    }

    public static async Task<ProcessStageResult> ClassificationQuestionAsync(string directory, Guid executionId, string access, Guid documentId, string markdown)
    {
        using var wire = new PromptWire("classification.png")
        {
            Artifacts = new object[] { new { name = "Классифицируемое изображение.png", imagePath = "classification.png" },
                new { name = "Назначение.md", markdown, documentType = "Supporting", replacesArtifactId = documentId } },
            Question = "Что показывают приложенные изображение и документ: желаемый вид, состояние до исправления или текущий результат? Это уточнение назначения, не приёмка реализации.",
        };
        using var http = new HttpClient(wire);
        var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var result = await client.PromptStageAsync("ses_classification", directory, executionId, "fixture/model", null,
            "Preserve permissions.", "Clarify only the ambiguous attached evidence.", access, null, timeout.Token);
        AssertInstructions(wire.Systems.Single());
        Check(wire.Texts.Single().Contains(access, StringComparison.Ordinal), "Scoped access arrived only after work.");
        var original = await File.ReadAllBytesAsync(Path.Combine(directory, "classification.png"));
        Check(result.UserPrompt == wire.Question && result.Artifacts.Count == 2 && result.Artifacts.All(item => item.Role is null) &&
            result.Artifacts.Single(item => item.Image is not null).Image!.ReadValidated().SequenceEqual(original) &&
            result.Artifacts.Single(item => item.Image is null).Markdown == markdown && result.Artifacts.Single(item => item.Image is null).ReplacesArtifactId == documentId,
            "Classification question lost the actual image/document, assigned an unknown role, or replaced the wrong edition.");
        return result;
    }

    private static void AssertInstructions(string system)
    {
        foreach (var phrase in new[] { "imagePath", "current working directory", "PNG, JPEG and WebP", "10 MB", "25 MB", "userPrompt",
            "Markdown image link", "outside", "absolute local path", "does not move/change the original", "permission", "before", "question tool", "Reference", "Material", "not user acceptance",
            "fresh screenshot", "dirty worktree", "BEFORE cleanup", "not HEAD alone", "capture time", "unchanged current result", "configured handoff",
            "do not attach an old image instead", "necessary remaining work", "classify it yourself", "actual artifact", "SAME Stage result", "actual complete document",
            "ORIGINAL artifact", "expectedRole", "HTTP 409", "keep it unknown", "not Stage approval" })
            Check(system.Contains(phrase, StringComparison.Ordinal), "Image publication instructions missing from work: " + phrase);
    }

    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }

    private sealed class PromptWire(string imagePath = "screen.png") : HttpMessageHandler
    {
        public List<string> Systems { get; } = [];
        public List<string> Ids { get; } = [];
        public List<string> Texts { get; } = [];
        public object? Artifacts { get; init; }
        public string Question { get; init; } = "Посмотрите приложенный снимок. Принимаете результат?";
        private string? current;
        public void Clear() { Systems.Clear(); Ids.Clear(); Texts.Clear(); current = null; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Post)
            {
                using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                current = payload.RootElement.GetProperty("messageID").GetString()!;
                Systems.Add(payload.RootElement.GetProperty("system").GetString()!);
                Ids.Add(current);
                Texts.Add(payload.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!);
                return Json(new { });
            }
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/message", StringComparison.Ordinal))
            {
                if (current is null) return Json(Array.Empty<object>());
                var result = new { title = (string?)null, description = (string?)null, userPrompt = Question,
                    conclusion = "Существующий снимок приложен, повторного прогона нет.", repeatReason = (string?)null, taskNumber = (string?)null, parentBranch = (string?)null,
                    artifacts = Artifacts ?? new[] { new { name = "Screenshot.png", imagePath } } };
                return Json(new object[] {
                    new { info = new { id = current, role = "user" }, parts = Array.Empty<object>() },
                    new { info = new { id = "answer", role = "assistant", parentID = current, finish = "stop", time = new { completed = 1 } },
                        parts = new[] { new { type = "text", text = JsonSerializer.Serialize(result) } } },
                });
            }
            return path.EndsWith("/status", StringComparison.Ordinal) ? Json(new { }) : Json(Array.Empty<object>());
        }

        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    }
}
