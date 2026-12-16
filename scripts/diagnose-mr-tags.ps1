param(
    [string]$BaseUrl = 'http://127.0.0.1:5207',
    [guid]$ProjectId = '37db93da-0111-4b8f-ba22-db7b003d91bb',
    [string]$Directory,
    [string]$Branch,
    [switch]$Refresh
)

$ErrorActionPreference = 'Stop'
$url = "$($BaseUrl.TrimEnd('/'))/api/plugins/gitlab-mr-search/projects/$ProjectId/tags"
$before = Invoke-RestMethod $url
$rows = @($before.snapshot.rows)
[pscustomobject]@{
    Phase = 'Before'; Updating = $before.updating; StorageError = $before.storageError
    Rows = $rows.Count; Errors = @($rows | Where-Object error).Count
} | ConvertTo-Json -Compress
if (-not $Refresh) { return }
if (-not $Directory -or -not $Branch) { throw 'Refresh requires the exact Directory and Branch.' }
$old = $rows | Where-Object { $_.path -ceq $Directory -and $_.branch -ceq $Branch }
if (@($old).Count -ne 1) { throw 'Select exactly one existing snapshot row.' }
$old | Select-Object path, branch, state, observedAt, error | ConvertTo-Json -Compress
$query = 'directory=' + [uri]::EscapeDataString($Directory) + '&branch=' + [uri]::EscapeDataString($Branch)
$clock = [Diagnostics.Stopwatch]::StartNew()
$ack = Invoke-RestMethod "$url/refresh?$query" -Method Post
$ack | ConvertTo-Json -Compress
if ($ack.path -cne $Directory -or $ack.branch -cne $Branch -or -not $ack.attemptId) { throw 'Refresh acknowledgement does not match.' }
$lastState = ''
do {
    Start-Sleep -Seconds 2
    $view = Invoke-RestMethod $url
    $row = $view.snapshot.rows | Where-Object { $_.path -ceq $Directory -and $_.branch -ceq $Branch }
    if ($row.attemptId -eq $ack.attemptId -and $row.state -ne $lastState) {
        [pscustomobject]@{
            Phase = 'Observed'; Seconds = [math]::Round($clock.Elapsed.TotalSeconds, 1)
            State = $row.state; AttemptId = $row.attemptId; ObservedAt = $row.observedAt
            Error = $row.error; Items = @($row.items).Count
        } | ConvertTo-Json -Compress
        $lastState = $row.state
    }
    if ($row.attemptId -eq $ack.attemptId -and $row.state -notin @('Queued', 'Running')) {
        if ($row.state -ne 'Ready' -or $row.error -or -not $row.observedAt -or
            [datetimeoffset]$row.observedAt -le [datetimeoffset]$old.observedAt) {
            throw 'Refresh did not produce a new successful observation; previous data must be retained.'
        }
        return
    }
} while ($clock.Elapsed.TotalSeconds -lt 210)
throw "Outcome unknown for attempt $($ack.attemptId). Read tags again; do not automatically repeat POST."
