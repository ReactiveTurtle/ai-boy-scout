using System.Collections.Concurrent;
using System.Text.Json;

internal static class SharingPrimitiveProbe
{
    public static async Task RunAsync(string output, CancellationToken token)
    {
        var rows = new List<object>();
        foreach (var share in new[] { FileShare.Read, FileShare.Read | FileShare.Delete, FileShare.ReadWrite | FileShare.Delete })
        foreach (var operation in new[] { "Move", "Replace" })
        {
            var folder = Path.Combine(output, "sharing-probe", share.ToString().Replace(", ", "-") + "-" + operation); Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, "state.json"); await File.WriteAllTextAsync(file, "{\"value\":0}", token);
            var errors = new ConcurrentDictionary<string, int>(); var reads = 0; var writes = 0;
            // Keep one exact old handle while publishing several new generations.
            using (var pinned = new FileStream(file, FileMode.Open, FileAccess.Read, share))
            {
                for (var index = 1; index <= 3; index++) Publish(index, "pinned");
                using var old = JsonDocument.Parse(pinned);
                if (old.RootElement.GetProperty("value").GetInt32() != 0) throw new Exception("Primitive did not preserve pinned old generation");
            }
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var readers = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        try
                        {
                            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, share);
                            using var json = JsonDocument.Parse(stream); _ = json.RootElement.GetProperty("value").GetInt32(); Interlocked.Increment(ref reads);
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { Record("read", error); }
                    }
                }, token)).ToArray();
                try { for (var index = 4; index <= 403; index++) Publish(index, "concurrent"); }
                finally { stop.Cancel(); await Task.WhenAll(readers); }
            }
            rows.Add(new { share = share.ToString(), operation, reads, writes, errors });
            void Publish(int value, string phase)
            {
                var temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.WriteAllText(temporary, JsonSerializer.Serialize(new { value }));
                    if (operation == "Move") File.Move(temporary, file, true); else File.Replace(temporary, file, null);
                    writes++;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Record(phase, error); }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            void Record(string phase, Exception error) => errors.AddOrUpdate(phase + ":" + error.GetType().Name + ":0x" + error.HResult.ToString("X8"), 1, (_, count) => count + 1);
        }
        await File.WriteAllTextAsync(Path.Combine(output, "sharing-probe.json"), JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine("Sharing primitive experiment completed: " + output);
        foreach (var row in rows) Console.WriteLine(JsonSerializer.Serialize(row));
    }
}
