param([Parameter(Mandatory=$true)][Guid]$ProjectId)
$ErrorActionPreference='Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$owner='http://127.0.0.1:5207/api/plugins/tasks/projects/'+$ProjectId
$config=Invoke-RestMethod "$owner/jira" -TimeoutSec 20
$monitor=Invoke-RestMethod "$owner/jira/monitor" -TimeoutSec 20
if ($config.tokenSource -cne 'environment' -or $config.baseUrl -cne 'https://jira.travelline.ru' -or $monitor.monitor.account.baseUrl -cne $config.baseUrl) { throw 'Exact configured environment connection not confirmed; no upstream request.' }
$secret=[Environment]::GetEnvironmentVariable('JIRA_TOKEN','Process')
if ([string]::IsNullOrWhiteSpace($secret)) { $secret=[Environment]::GetEnvironmentVariable('JIRA_TOKEN','User') }
if ([string]::IsNullOrWhiteSpace($secret)) { throw 'JIRA_TOKEN missing; no request made.' }
$handler=[System.Net.Http.HttpClientHandler]::new(); $handler.AllowAutoRedirect=$false; $handler.UseCookies=$false
$client=[System.Net.Http.HttpClient]::new($handler); $client.Timeout=[TimeSpan]::FromSeconds(15)
$client.DefaultRequestHeaders.Authorization=[System.Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer',$secret)
$client.DefaultRequestHeaders.Accept.ParseAdd('application/json')
function GetBounded([string]$path) {
 $deadline=[Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds(15))
 $response=$null
 try {
  $response=$client.GetAsync($config.baseUrl+$path,[System.Net.Http.HttpCompletionOption]::ResponseHeadersRead,$deadline.Token).GetAwaiter().GetResult()
  if (-not $response.IsSuccessStatusCode) { throw ('Jira HTTP '+[int]$response.StatusCode+'; no body logged, no retry/redirect.') }
  if ($response.Content.Headers.ContentType.MediaType -ne 'application/json') { throw 'Jira returned non-JSON; no body logged.' }
  $stream=$response.Content.ReadAsStreamAsync($deadline.Token).GetAwaiter().GetResult(); $memory=[IO.MemoryStream]::new(); $buffer=[byte[]]::new(4096)
  try { while (($n=$stream.ReadAsync($buffer,0,$buffer.Length,$deadline.Token).GetAwaiter().GetResult()) -gt 0) { if ($memory.Length+$n -gt 1048576) {throw 'Jira response exceeds 1MiB.'}; $memory.Write($buffer,0,$n) }; return ([Text.Encoding]::UTF8.GetString($memory.ToArray()) | ConvertFrom-Json -Depth 40) } finally {$stream.Dispose();$memory.Dispose()}
 } finally {if ($null -ne $response) {$response.Dispose()};$deadline.Dispose()}
}
try {
 $self=GetBounded '/rest/api/2/myself'
 if ($self.key -cne $monitor.monitor.account.key -or -not $self.active) {throw 'Pinned Jira user not confirmed; stopped.'}
 $fields=GetBounded '/rest/api/2/field'
 $sprint=@($fields | Where-Object {$_.schema.custom -ceq 'com.pyxis.greenhopper.jira:gh-sprint'})
 if ($sprint.Count -ne 1 -or $sprint[0].id -cnotmatch '^customfield_[1-9][0-9]{0,18}$') {throw 'Sprint schema not unique/valid; stopped.'}
 $field=$sprint[0].id
 $ids=@($monitor.monitor.items | Select-Object -First 2 | ForEach-Object {$_.issue.id})
 if ($ids.Count -ne 2 -or @($ids | Where-Object {$_ -cnotmatch '^[1-9][0-9]{0,18}$'}).Count) {throw 'No bounded pinned issue sample.'}
 $result=GetBounded ('/rest/api/2/search?jql='+[Uri]::EscapeDataString('id in ('+($ids -join ',')+') ORDER BY id ASC')+'&startAt=0&maxResults=2&fields=summary,status,assignee,updated,'+$field+'&expand=versionedRepresentations')
 [pscustomobject]@{authenticated=$true; sprintField=$field; total=$result.total; issues=@($result.issues | ForEach-Object {[pscustomobject]@{id=$_.id; hasFields=$null -ne $_.fields; representationKeys=@($_.versionedRepresentations.PSObject.Properties.Name); sprintVersions=@($_.versionedRepresentations.$field.PSObject.Properties.Name); sprintV2=$_.versionedRepresentations.$field.'2'}})} | ConvertTo-Json -Depth 12
} finally {$client.Dispose();$handler.Dispose();$secret=$null}
