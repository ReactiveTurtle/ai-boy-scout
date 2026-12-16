param(
    [string]$BaseUrl = 'http://127.0.0.1:5207',
    [Guid]$ProjectId = '37db93da-0111-4b8f-ba22-db7b003d91bb',
    [string]$Directory = 'C:\projects\service-management\.worktrees\feature-TRAVELLINE-35160-handle-invalid-public-availability-requests',
    [string]$IssueKey = 'TRAVELLINE-35160',
    [switch]$Lookup,
    [string]$Output = 'artifacts/wish6-installed-find.json'
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
if ($IssueKey -cnotmatch '^[A-Z][A-Z0-9_]*-[1-9][0-9]*$') { throw 'Invalid issue key.' }
$local = [uri]$BaseUrl
if (-not $local.IsLoopback -or $local.UserInfo -or $local.Query -or $local.Fragment) { throw 'Use the local host listener.' }
function Configured($name) {
    $value = [Environment]::GetEnvironmentVariable($name, 'Process')
    if (-not $value) { $value = [Environment]::GetEnvironmentVariable($name, 'User') }
    $value
}
$jiraBase = Configured 'JIRA_BASE_URL'; $secret = Configured 'JIRA_TOKEN'; $jira = [uri]$jiraBase
if (-not $secret -or $jira.Scheme -ne 'https' -or $jira.UserInfo -or $jira.Query -or $jira.Fragment) { throw 'Configured Jira HTTPS origin/token required.' }
$handler = [Net.Http.HttpClientHandler]::new(); $handler.AllowAutoRedirect = $false
$client = [Net.Http.HttpClient]::new($handler); $client.Timeout = [timespan]::FromSeconds(15)
$client.DefaultRequestHeaders.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $secret)
try {
    $response = $client.GetAsync($jiraBase.TrimEnd('/') + '/rest/api/2/issue/' + $IssueKey + '/remotelink').GetAwaiter().GetResult()
    if (-not $response.IsSuccessStatusCode) { throw ('Jira remote-link read: HTTP ' + [int]$response.StatusCode) }
    $links = @($response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json)
    $urls = @($links | ForEach-Object { $_.object.url } | Where-Object { $_ -match '/-/merge_requests/[1-9][0-9]*$' })
    $response.Dispose()
} finally { $client.Dispose() }
$catalog = Invoke-RestMethod ($BaseUrl.TrimEnd('/') + '/api/plugin-catalog/gitlab-mr-search?projectId=' + $ProjectId) -TimeoutSec 15
if (-not $catalog.available) { throw 'MR search owner is unavailable; no fallback.' }
$timer = [Diagnostics.Stopwatch]::StartNew()
$route = if ($Lookup) {
    if ($urls.Count -ne 1) { throw 'This operational sample requires one explicit Jira MR URL; no automatic choice.' }
    '/merge-request?url=' + [uri]::EscapeDataString($urls[0])
} else { '/merge-requests?directory=' + [uri]::EscapeDataString($Directory) }
$result = Invoke-WebRequest ($BaseUrl.TrimEnd('/') + '/api/plugins/gitlab-mr-search/projects/' + $ProjectId + $route) -TimeoutSec 100 -SkipHttpErrorCheck
$body = $result.Content | ConvertFrom-Json
$matches = if ($Lookup) { @($body | Where-Object { $urls -ccontains $_.url -and $_.sourceStatus -eq 'Available' }) } else { @($body.candidates | Where-Object { $urls -ccontains $_.url }) }
$evidence = [ordered]@{
    observedAt = [datetimeoffset]::UtcNow.ToString('o'); issueKey = $IssueKey
    pluginVersion = $catalog.version; projectId = $ProjectId; directory = $(if ($Lookup) { $null } else { $Directory }); operation = $(if ($Lookup) { 'lookup' } else { 'find' })
    jiraMrUrls = $urls; statusCode = [int]$result.StatusCode; seconds = $timer.Elapsed.TotalSeconds
    result = $body; matchingCandidates = @($matches)
}
$target = [IO.Path]::GetFullPath($Output); [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
$evidence | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $target -Encoding utf8
if ([int]$result.StatusCode -ne 200) { throw ('Find unavailable: HTTP ' + [int]$result.StatusCode + '; evidence: ' + $target) }
if ($matches.Count -eq 0) { throw ('No exact Jira URL in the owner search coverage; not proof of no MR. Evidence: ' + $target) }
Write-Output ('PASS read-only Jira URL / ' + $(if ($Lookup) { 'known MR source identity' } else { 'exact worktree MR comparison' }) + '; matches=' + $matches.Count + '; evidence: ' + $target)
