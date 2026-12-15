using System.Text;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;

namespace TodoGraph.AppHost;

// Host infrastructure, deliberately independent of optional-plugin lifetime.
// Enabled only by the background runner (or an explicitly isolated test directory).
public sealed class HostFileLogging : IDisposable
{
    public const long FileLimitBytes = 50L * 1024 * 1024;
    public const int RetainedFiles = 8; // 400 MiB + two bounded 50-MiB launcher files.
    public static readonly TimeSpan Retention = TimeSpan.FromDays(14);
    private readonly TextWriter originalOut = Console.Out;
    private readonly TextWriter originalError = Console.Error;
    private readonly TextWriter capturedOut;
    private readonly TextWriter capturedError;
    private int writeFailure;
    public Logger Logger { get; }

    public static HostFileLogging? StartFromEnvironment()
    {
        var directory = Environment.GetEnvironmentVariable("TODOGRAPH_LOG_DIRECTORY");
        return string.IsNullOrWhiteSpace(directory) ? null : new HostFileLogging(directory);
    }

    public HostFileLogging(string directory, long fileLimitBytes = FileLimitBytes,
        int retainedFiles = RetainedFiles, TimeSpan? retention = null)
    {
        if (!Path.IsPathFullyQualified(directory) || fileLimitBytes <= 0 || retainedFiles <= 0)
            throw new ArgumentException("An absolute owned log directory and positive limits are required.");
        directory = Path.GetFullPath(directory);
        RejectLinks(directory);
        Directory.CreateDirectory(directory);
        foreach (var path in Directory.EnumerateFiles(directory, "host-*.log")) RejectLinks(path);
        // Check writability before handing errors to a logging sink's self-diagnostics.
        var probe = Path.Combine(directory, ".logging-probe-" + Guid.NewGuid().ToString("N"));
        using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                   4096, FileOptions.DeleteOnClose)) { }
        Serilog.Debugging.SelfLog.Enable(message =>
        {
            // A failed retention delete must not create an endless sequence of
            // new rolls. Stop file events until restart and report via the
            // separately bounded launcher path, never via captured Console.
            Interlocked.Exchange(ref writeFailure, 1);
            originalError.WriteLine("Host file logging failed; check log permissions/free space/locked files and restart. " + message);
        });
        Logger = new LoggerConfiguration().MinimumLevel.Verbose()
            .Filter.ByIncludingOnly(_ => Volatile.Read(ref writeFailure) == 0)
            .WriteTo.File(Path.Combine(directory, "host-.log"),
                rollingInterval: RollingInterval.Day, fileSizeLimitBytes: fileLimitBytes,
                rollOnFileSizeLimit: true, retainedFileCountLimit: retainedFiles,
                retainedFileTimeLimit: retention ?? Retention, encoding: new UTF8Encoding(false),
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
        capturedOut = new ConsoleWriter(Logger.ForContext("SourceContext", "Console.Stdout"), LogEventLevel.Information);
        capturedError = new ConsoleWriter(Logger.ForContext("SourceContext", "Console.Stderr"), LogEventLevel.Error);
        Logger.Information("Host file logging enabled; size and 14-day retention apply to host-* only.");
        if (Volatile.Read(ref writeFailure) != 0)
        {
            capturedOut.Dispose(); capturedError.Dispose(); Logger.Dispose();
            Serilog.Debugging.SelfLog.Disable();
            throw new IOException("Bounded host file logging could not initialize; see launcher diagnostics.");
        }
        Console.SetOut(capturedOut);
        Console.SetError(capturedError);
    }

    public void Configure(ILoggingBuilder logging)
    {
        logging.ClearProviders();
        // AddSerilog installs a provider-wide Trace filter, overriding appsettings
        // category levels. Register the provider directly to preserve those rules.
        logging.AddProvider(new SerilogLoggerProvider(Logger, dispose: false));
    }

    private static void RejectLinks(string path)
    {
        for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Resolve the owned log directory before use; reparse points are not supported: " + current);
    }

    public void Dispose()
    {
        Console.SetOut(originalOut);
        Console.SetError(originalError);
        capturedOut.Dispose();
        capturedError.Dispose();
        Logger.Dispose();
        Serilog.Debugging.SelfLog.Disable();
    }

    private sealed class ConsoleWriter(Serilog.ILogger logger, LogEventLevel level) : TextWriter
    {
        private readonly StringBuilder pending = new();
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value)
        {
            lock (pending)
            {
                if (value == '\n') Emit();
                else if (value != '\r')
                {
                    pending.Append(value);
                    // Bound raw Console writes without losing the remainder of long diagnostics.
                    if (pending.Length >= 8192 && !char.IsHighSurrogate(value)) Emit();
                }
            }
        }
        public override void Write(string? value)
        {
            if (value is null) return;
            lock (pending) foreach (var character in value) Write(character);
        }
        public override void Flush() { lock (pending) Emit(); }
        protected override void Dispose(bool disposing) { if (disposing) Flush(); base.Dispose(disposing); }
        private void Emit()
        {
            if (pending.Length == 0) return;
            logger.Write(level, "{ConsoleOutput}", pending.ToString());
            pending.Clear();
        }
    }
}
