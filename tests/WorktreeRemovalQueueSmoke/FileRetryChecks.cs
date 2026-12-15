using TodoGraph.GitWorktreesPlugin;

internal static class FileRetryChecks
{
    internal static async Task Run(CancellationToken token)
    {
        static IOException Sharing(int code) => new("Owned sharing fixture", unchecked((int)0x80070000) | code);
        foreach (var code in new[] { 32, 33, 5, 145 })
        {
            var attempts = 0;
            try { await RemovalFileRetry.Run(() => { attempts++; throw Sharing(code); }, token); }
            catch (IOException) { }
            if (attempts != (code is 32 or 33 ? 4 : 1)) throw new Exception("Unexpected retry count for Win32 " + code);
        }
        var calls = 0;
        await RemovalFileRetry.Run(() => { if (++calls < 3) throw Sharing(32); return Task.CompletedTask; }, token);
        if (calls != 3) throw new Exception("Transient retry failed");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        calls = 0;
        try { await RemovalFileRetry.Run(() => { calls++; cancel.Cancel(); throw Sharing(32); }, cancel.Token); }
        catch (OperationCanceledException) { }
        if (calls != 1) throw new Exception("Cancellation retried filesystem work");
        calls = 0;
        try { await RemovalFileRetry.Run(() => { if (++calls == 1) throw Sharing(32); throw new InvalidOperationException("Identity changed"); }, token); }
        catch (InvalidOperationException) { }
        if (calls != 2) throw new Exception("Identity guard was retried");
        calls = 0;
        try { await RemovalFileRetry.Run(() => { calls++; throw new UnauthorizedAccessException(); }, token); }
        catch (UnauthorizedAccessException) { }
        if (calls != 1) throw new Exception("ACL error retried");
        Console.WriteLine("PASS bounded file retry: only sharing/lock 32/33, four attempts, transient success, cancellation, identity and ACL refusal.");
    }
}
