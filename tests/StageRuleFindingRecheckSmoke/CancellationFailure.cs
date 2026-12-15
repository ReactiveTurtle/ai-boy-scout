using static Flow;

static class CancellationFailure
{
    public static bool IsExpected(Exception error, CancellationToken caller, bool requestedByFixture) =>
        requestedByFixture && caller.IsCancellationRequested && (error is OperationCanceledException ||
            error is InvalidOperationException { Message: "Readonly инструменты перепроверки отключились." });

    public static void Verify()
    {
        var cancelled = new CancellationToken(canceled: true);
        foreach (var error in new Exception[] { new OperationCanceledException(), new InvalidOperationException("Readonly инструменты перепроверки отключились.") })
        {
            Check(IsExpected(error, cancelled, true), "Supported cancellation interleaving rejected.");
            Check(!IsExpected(error, default, true), "Failure before caller cancellation was masked.");
            Check(!IsExpected(error, cancelled, false), "Global timeout without fixture cancellation was masked.");
        }
        foreach (var error in new Exception[] { new Exception("Cancelled recheck succeeded."), new InvalidOperationException("Unrelated failure"),
            new UnauthorizedAccessException("Permission drift"), new System.Text.Json.JsonException("Invalid answer"), new IOException("Transport failure") })
            Check(!IsExpected(error, cancelled, true), "Unrelated or successful completion was masked as cancellation.");
        Console.WriteLine("PASS: cancellation expectation accepts both work/bridge failures only after actual fixture+caller cancellation; unrelated failures and success remain errors.");
    }
}
