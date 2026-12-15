using System.Diagnostics;
using System.Text;

namespace TodoGraph.Api.Projects;

public sealed class WindowsProjectFolderPicker : IProjectFolderPicker
{
    private const string PickerScript = """
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
        Add-Type -AssemblyName System.Windows.Forms
        $dialog = New-Object System.Windows.Forms.FolderBrowserDialog
        $dialog.Description = 'Выберите папку проекта'
        $dialog.ShowNewFolderButton = $false
        try {
            if ($dialog.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
                [Console]::Out.WriteLine($dialog.SelectedPath)
            }
        }
        finally {
            $dialog.Dispose()
        }
        """;

    private readonly SemaphoreSlim pickerGate = new(1, 1);

    public async Task<string?> PickFolderAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The native project folder picker is available only on Windows.");

        await pickerGate.WaitAsync(cancellationToken);
        Process? process = null;
        try
        {
            var encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(PickerScript));
            var startInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            startInfo.ArgumentList.Add("-NoLogo");
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-STA");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-EncodedCommand");
            startInfo.ArgumentList.Add(encodedScript);

            process = new Process { StartInfo = startInfo };
            if (!process.Start())
                throw new InvalidOperationException("The native folder picker could not be started.");

            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            var output = await outputTask;
            _ = await errorTask;
            if (process.ExitCode != 0)
                throw new InvalidOperationException("The native folder picker exited with an error.");

            var selectedPath = output.Trim();
            if (selectedPath.Length == 0) return null;
            if (!Path.IsPathFullyQualified(selectedPath) || !Directory.Exists(selectedPath))
                throw new InvalidOperationException("The folder picker did not return an existing absolute path.");

            return selectedPath;
        }
        catch (OperationCanceledException)
        {
            if (process is { HasExited: false })
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
            }
            throw;
        }
        finally
        {
            process?.Dispose();
            pickerGate.Release();
        }
    }
}
