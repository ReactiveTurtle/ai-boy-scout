# Explicit one-time maintenance, never part of ordinary retention.
function Remove-TodoGraphLegacyApiLog {
    param([Parameter(Mandatory=$true)][string]$Directory,
          [Parameter(Mandatory=$true)][datetime]$StartedAfter)
    $ErrorActionPreference = 'Stop'
    if (-not $env:BOY_SCOUT_UPDATE_SESSION -or $env:BOY_SCOUT_UPDATE_MODE -ne 'Exclusive') {
        throw 'Legacy log cleanup requires the Exclusive application update lock.'
    }
    Assert-TodoGraphLogPath $Directory
    $fresh = $false
    foreach ($file in @(Get-ChildItem -LiteralPath $Directory -Filter 'host-*.log' -File)) {
        Assert-TodoGraphLogPath $file.FullName
        # NTFS directory enumeration can report stale zero size/mtime while the
        # writer stays open. Use a shared read handle and actual event timestamps.
        $read = [IO.File]::Open($file.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read,
            ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
        try {
            if ($read.Length -eq 0) { continue }
            [void]$read.Seek([Math]::Max(0, $read.Length - 65536), [IO.SeekOrigin]::Begin)
            $reader = [IO.StreamReader]::new($read, [Text.Encoding]::UTF8, $true, 4096, $true)
            try { $tail = $reader.ReadToEnd() } finally { $reader.Dispose() }
            foreach ($match in [regex]::Matches($tail, '(?m)^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} [+-]\d{2}:\d{2}) \[')) {
                $eventTime = [datetimeoffset]::ParseExact($match.Groups[1].Value, 'yyyy-MM-dd HH:mm:ss.fff zzz', [Globalization.CultureInfo]::InvariantCulture)
                if ($eventTime.UtcDateTime -ge $StartedAfter.ToUniversalTime()) { $fresh = $true; break }
            }
        } finally { $read.Dispose() }
        if ($fresh) { break }
    }
    if (-not $fresh) { throw 'No newly written bounded host log event; legacy history was preserved.' }
    $legacy = Join-Path $Directory 'api.log'
    Assert-TodoGraphLogPath $legacy
    if (-not (Test-Path -LiteralPath $legacy -PathType Leaf)) { return }
    $volume = [IO.DriveInfo]::new([IO.Path]::GetPathRoot([IO.Path]::GetFullPath($legacy)))
    $freeBefore = $volume.AvailableFreeSpace
    # One exclusive handle: a remaining writer prevents deletion. DeleteOnClose
    # avoids closing a probe and deleting a potentially replaced file by name.
    $stream = [IO.FileStream]::new($legacy, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite,
        [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)
    $length = $stream.Length
    $stream.Dispose()
    if (Test-Path -LiteralPath $legacy) { throw 'Legacy log deletion was not confirmed.' }
    Write-Host "Deleted only legacy api.log ($length bytes); no archive or tail was retained."
    $freeAfter = $volume.AvailableFreeSpace
    Write-Host "Volume free bytes before deletion: $freeBefore; after deletion: $freeAfter; observed delta: $($freeAfter - $freeBefore)."
}
