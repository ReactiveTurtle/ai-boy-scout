using System.Reflection;
using System.Runtime.ExceptionServices;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Api.FileComments;

internal static class InlineValidatorChecks
{
    public static void Run()
    {
        // Exercise the production internal validator without making a testing API public.
        var method = typeof(TaskFileCommentService).Assembly.GetType("TodoGraph.Api.FileComments.TaskFileCommentLineValidator")!.GetMethod("Read")!;
        TaskFileCommentLineContext Read(string patch, string side, int number)
        {
            var file = new GitDiffFile("f", "f.cs", null, "Modified", "Tracked", "Text", null, patch) { Version = new("v1:" + new string('A', 64), "ContentFingerprint") };
            try { return (TaskFileCommentLineContext)method.Invoke(null, [file, new TaskFileCommentLine(side, number)])!; }
            catch (TargetInvocationException error) when (error.InnerException is not null) { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
        }
        void Reject(string patch, string side, int number)
        {
            try { Read(patch, side, number); } catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return; }
            throw new Exception("Invalid inline address accepted: " + side + "/" + number);
        }
        const string patch = "diff --git a/f.cs b/f.cs\n--- a/f.cs\n+++ b/f.cs\n@@ -1,2 +1,2 @@ heading\n context\n-old\n+new\n@@ -10 +10 @@\n-last\n+last changed\n\\ No newline at end of file\n";
        foreach (var side in new[] { "Old", "New" }) Check(Read(patch, side, 1).Text == "context", "Context side coordinate");
        Check(Read(patch, "Old", 2).Text == "old" && Read(patch, "New", 2).Text == "new", "Removed and current streams are distinct");
        Check(Read(patch, "New", 10).Text == "last changed", "Hunk coordinates are file numbers, not ordinals");
        Reject(patch, "New", 3); Reject(patch, "Old", 5); Reject(patch, "New", 11);
        Check(Read("@@ -0,0 +1 @@\n+new\n", "New", 1).Text == "new", "Zero-length old side and omitted count");
        Reject("@@ -0,0 +1 @@\n+new\n", "Old", 1);
        Reject("@@ -1,2 +1,2 @@\n-a\n+b\n", "New", 1); // Truncated hunk even if the requested line was encountered.
        Reject("@@ -1 +1 @@\n-a\n+b\n@@ -1 +1 @@\n-a\n+c\n", "New", 1);
        Reject("@@ -0 +1 @@\n-a\n+b\n", "New", 1);
        Reject("@@ -2147483648 +1 @@\n-a\n+b\n", "New", 1);
        Reject("@@ -1 +1 @@\n-a\n+" + new string('x', 8001) + "\n", "New", 1);
        Check(Read("@@ -1 +1 @@\r\n-a\r\n+b\r\n", "New", 1).Text == "b", "Source line excludes CRLF terminator");
        Console.WriteLine("PASS production inline validator: old/new/context/multi-hunk/zero/CRLF, omitted/EOF, truncated/duplicate/invalid/long line fail closed.");
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
