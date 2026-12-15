function Invoke-OwnedProbeProcess {
    param([Parameter(Mandatory = $true)][string]$Arguments, [Parameter(Mandatory = $true)][string]$Output, [int]$TimeoutMilliseconds = 300000)
    if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
    New-Item -ItemType Directory -Path $Output -Force | Out-Null
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = 'node'
    $start.Arguments = $Arguments
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $process = New-Object Diagnostics.Process
    $process.StartInfo = $start
    try {
        if (-not $process.Start()) { throw 'Could not start the owned Node diagnostic.' }
        # Retain this Process and its native handle until ExitCode is read.
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $record = [ordered]@{ processId = $process.Id; arguments = $Arguments; startedAt = [DateTimeOffset]::UtcNow.ToString('o'); exitCode = $null }
        $record | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Output 'invocation.json') -Encoding UTF8
        if (-not $process.WaitForExit($TimeoutMilliseconds)) {
            $process.Kill()
            $null = $process.WaitForExit(5000)
            throw ('Owned Node diagnostic deadline reached. Inspect only this invocation before any retry: ' + $Output)
        }
        $exitCode = $process.ExitCode
        if ($null -eq $exitCode) { throw 'Owned Node exit code is unavailable; do not infer success.' }
        [IO.File]::WriteAllText((Join-Path ([IO.Path]::GetFullPath($Output)) 'probe.stdout.log'), $stdout.GetAwaiter().GetResult())
        [IO.File]::WriteAllText((Join-Path ([IO.Path]::GetFullPath($Output)) 'probe.stderr.log'), $stderr.GetAwaiter().GetResult())
        $record.exitCode = $exitCode
        $record | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Output 'invocation.json') -Encoding UTF8
        return [pscustomobject]$record
    } finally { $process.Dispose() }
}
