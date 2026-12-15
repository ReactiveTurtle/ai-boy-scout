# Small .NET Framework/PowerShell capture for failures before the net10 host logger
# can initialize. Normal application logs are handled by Serilog in the host.
function Get-TodoGraphLogDirectory {
    $dataPath = Join-Path $env:LOCALAPPDATA 'todo-graph-v2'
    [IO.Directory]::CreateDirectory($dataPath) | Out-Null
    $root = Get-Item -LiteralPath $dataPath -Force
    # Only the installation's explicit root junction is permitted.
    $resolved = if ($root.Attributes -band [IO.FileAttributes]::ReparsePoint) { @($root.Target)[0] } else { $root.FullName }
    if (-not [IO.Path]::IsPathRooted($resolved)) { throw 'The data root must resolve to an absolute path.' }
    return Join-Path $resolved 'logs'
}

function Assert-TodoGraphLogPath {
    param([string]$Path)
    for ($current = [IO.Path]::GetFullPath($Path); $current; $current = [IO.Path]::GetDirectoryName($current)) {
        if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Logging refuses reparse point: $current"
        }
    }
}

function Write-TodoGraphLauncherLog {
    param([Parameter(Mandatory=$true)][string]$Directory, [Parameter(Mandatory=$true)][string]$Message,
          [long]$MaximumBytes = 52428800, [datetime]$Now = [datetime]::UtcNow)
    $ErrorActionPreference = 'Stop'
    if ($MaximumBytes -lt 256) { throw 'Launcher log limit is too small.' }
    Assert-TodoGraphLogPath $Directory
    [IO.Directory]::CreateDirectory($Directory) | Out-Null
    $current = Join-Path $Directory 'launcher.log'
    $previous = Join-Path $Directory 'launcher.previous.log'
    foreach ($path in @($Directory, $current, $previous)) {
        Assert-TodoGraphLogPath $path
    }
    if ((Test-Path -LiteralPath $previous) -and (Get-Item -LiteralPath $previous).LastWriteTimeUtc -lt $Now.AddDays(-14)) {
        [IO.File]::Delete($previous)
    }
    $encoding = New-Object Text.UTF8Encoding($false)
    # Native pre-bootstrap output is unusual; split very long records into bounded
    # chunks rather than letting a single record bypass the file-size budget.
    $chunkCharacters = [int][Math]::Max(16, [Math]::Min(8192, [Math]::Floor(($MaximumBytes - 128) / 4)))
    for ($offset = 0; $offset -lt $Message.Length; $offset += $chunkCharacters) {
        $chunk = $Message.Substring($offset, [Math]::Min($chunkCharacters, $Message.Length - $offset))
        $line = '[' + $Now.ToString('o') + '] ' + $chunk + [Environment]::NewLine
        $bytes = $encoding.GetBytes($line)
        if (Test-Path -LiteralPath $current) {
            $info = Get-Item -LiteralPath $current
            if ($info.Length + $bytes.Length -gt $MaximumBytes -or $info.LastWriteTimeUtc -lt $Now.AddDays(-14)) {
                if (Test-Path -LiteralPath $previous) { [IO.File]::Delete($previous) }
                [IO.File]::Move($current, $previous)
                if ((Get-Item -LiteralPath $previous).LastWriteTimeUtc -lt $Now.AddDays(-14)) { [IO.File]::Delete($previous) }
            }
        }
        $stream = [IO.File]::Open($current, [IO.FileMode]::Append, [IO.FileAccess]::Write, [IO.FileShare]::Read)
        try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
    }
}
