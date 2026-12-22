#requires -Version 7.5
param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
if (Test-Path $Output) { throw 'Use fresh private output.' }
. "$PSScriptRoot/../scripts/wish-correction-remote.ps1"
$assertions=0;$denials=0
function Check([bool]$Value,[string]$Name) { if (!$Value) { throw "Assertion failed: $Name" };$script:assertions++ }
function Deny([scriptblock]$Action,[string]$Name) {
    $failed=$false
    try { & $Action | Out-Null } catch { $failed=$true }
    Check $failed $Name;$script:denials++
}
function Bytes($Value) { return ,([Text.Encoding]::UTF8.GetBytes(($Value|ConvertTo-Json -Depth 16 -Compress))) }
function Copy-Q2Fixture($Value) { return ($Value|ConvertTo-Json -Depth 16 -Compress|ConvertFrom-Json -DateKind String) }
$now=[DateTimeOffset]::UtcNow
$at=$now.AddSeconds(-2).ToString('o');$start=$now.AddSeconds(-3).ToString('o');$end=$now.AddSeconds(-1).ToString('o')
$address=[pscustomobject]@{projectId='12345678-9abc-4def-8123-456789abcdef';externalLinkId='23456789-abcd-4ef0-9234-56789abcdef0';originalSession='ses_ownedQ2';originalWorktree='C:\Own Q2\Case'}
$source=@{state='Observed';pending=$false;observedAt=$at;code='Observed'}
$facts=@{contract='external-chat-workturn-facts-v1';complete=$true;pending=@{contract='external-chat-pending-facts-v1';projectId=$address.projectId;linkId=$address.externalLinkId;sessionId=$address.originalSession;confirmedDirectory=$address.originalWorktree;nativeState='Idle';startedAt=$start;finishedAt=$end;questions=$source;permissions=$source;queuedInput=$source;complete=$true;pending=$false;code='Observed'};terminal=@{state='Observed';code='Observed';latestIdleId='msg_idleQ2';idleCreated=$now.AddSeconds(-10).ToUnixTimeMilliseconds();outcome='succeeded';precedingAssistantId='msg_assistantQ2';assistantCompleted=$now.AddSeconds(-11).ToUnixTimeMilliseconds();finish='stop';observedAt=$at}}
$boundary=Read-WishCorrectionFacts (Bytes $facts) $address $now
Check ($boundary.expectedIdleId -ceq 'msg_idleQ2') 'valid complete strict Idle boundary'
$timeBase=$now.AddSeconds(-5).ToString("yyyy-MM-dd'T'HH:mm:ss",[Globalization.CultureInfo]::InvariantCulture)
foreach ($suffix in 'Z','+00:00','.1Z','.123Z','.1234567Z','.1234567+00:00') {
    $doc=Read-WishCorrectionJson (Bytes @{at=$timeBase+$suffix})
    try { $parsed=Get-WishCorrectionTime $doc.RootElement 'at' $now -Fresh;Check ($parsed.Offset -eq [TimeSpan]::Zero) "canonical UTC $suffix" } finally {$doc.Dispose()}
}
$serialized=[System.Text.Json.JsonSerializer]::Serialize[DateTimeOffset]($now.AddSeconds(-2),[System.Text.Json.JsonSerializerOptions]::new())
$doc=Read-WishCorrectionJson ([Text.Encoding]::UTF8.GetBytes('{"at":'+$serialized+'}'))
try { $parsed=Get-WishCorrectionTime $doc.RootElement 'at' $now -Fresh;Check ($parsed -eq $now.AddSeconds(-2)) 'actual STJ DateTimeOffset UTC' } finally {$doc.Dispose()}
foreach ($bad in @(($timeBase+'+01:00'),($timeBase+'-00:00'),$timeBase,($timeBase+'.Z'),($timeBase+'.12345678Z'),($timeBase.Replace('T',' ')+'Z'),$now.AddSeconds(-61).ToString('o'),$now.AddSeconds(1).ToString('o'),'1969-12-31T23:59:59Z','2026-02-30T12:00:00Z')) {
    $doc=Read-WishCorrectionJson (Bytes @{at=$bad})
    try { Deny { Get-WishCorrectionTime $doc.RootElement 'at' $now -Fresh } 'invalid/stale/future/offset timestamp' } finally {$doc.Dispose()}
}
foreach ($state in 'Running','Unknown','Archived','idle') {
    $changed=Copy-Q2Fixture $facts;$changed.pending.nativeState=$state
    Deny { Read-WishCorrectionFacts (Bytes $changed) $address $now } "state $state"
}
foreach ($name in 'questions','permissions','queuedInput') {
    foreach ($value in @($true,$null,'false',0)) {
        $changed=Copy-Q2Fixture $facts;$changed.pending.$name.pending=$value
        Deny { Read-WishCorrectionFacts (Bytes $changed) $address $now } "pending exact false $name"
    }
    $changed=Copy-Q2Fixture $facts;$changed.pending.$name.state='Unavailable'
    Deny { Read-WishCorrectionFacts (Bytes $changed) $address $now } "source unavailable $name"
    $changed=Copy-Q2Fixture $facts;$changed.pending.$name.observedAt=$now.AddSeconds(-61).ToString('o')
    Deny { Read-WishCorrectionFacts (Bytes $changed) $address $now } "source stale $name"
}
foreach ($mutation in @(
    {param($f) $f.complete='true'},
    {param($f) $f.contract='unrecognized'},
    {param($f) $f.pending.contract='unrecognized'},
    {param($f) $f.pending.projectId='00000000-0000-0000-0000-000000000001'},
    {param($f) $f.pending.sessionId='ses_other'},
    {param($f) $f.pending.confirmedDirectory='C:\Other'},
    {param($f) $f.pending.pending=$true},
    {param($f) $f.pending.complete=$null},
    {param($f) $f.pending.startedAt=$now.AddSeconds(1).ToString('o')},
    {param($f) $f.terminal.precedingAssistantId=$f.terminal.latestIdleId},
    {param($f) $f.terminal.finish='length'},
    {param($f) $f.terminal.outcome='failed'},
    {param($f) $f.terminal.idleCreated=$now.AddSeconds(1).ToUnixTimeMilliseconds()},
    {param($f) $f.terminal.assistantCompleted=$f.terminal.idleCreated+1},
    {param($f) $f.terminal.idleCreated='123'},
    {param($f) $f.terminal.observedAt=$now.AddSeconds(-70).ToString('o')}
)) {
    $changed=Copy-Q2Fixture $facts;& $mutation $changed
    Deny { Read-WishCorrectionFacts (Bytes $changed) $address $now } 'typed/address/time/boundary refusal'
}
$link=@{projectId=$address.projectId;linkId=$address.externalLinkId;observedAt=$at;session=@{sessionId=$address.originalSession;directory='C:\Own Q2\Case\';nativeDirectory='C:\NotFingerprint'}}
$read=Read-WishCorrectionLink (Bytes $link) $address $now
Check ($read.directory -ceq 'C:\Own Q2\Case\') 'exact protected directory retained'
$delivery=[pscustomobject]@{requestId='3456789a-bcde-4f01-a345-6789abcdef01';nativeMessageId='msg_tg_cont_3456789abcdef01a3456789abcdef01';directory=$read.directory;expectedIdleId=$boundary.expectedIdleId;expectedAssistantId=$boundary.expectedAssistantId;text='Owned fixture';preparedAt=$now.AddMinutes(-5).ToString('o');payloadFingerprint=''}
$delivery.nativeMessageId='msg_tg_cont_'+([guid]$delivery.requestId).ToString('N')
$delivery.payloadFingerprint=Get-WishCorrectionFingerprint $address $delivery
$receipt=@{contract='external-chat-conditional-continuation-v1';projectId=$address.projectId;linkId=$address.externalLinkId;sessionId=$address.originalSession;requestId=$delivery.requestId;nativeMessageId=$delivery.nativeMessageId;expectedIdleId=$delivery.expectedIdleId;expectedAssistantId=$delivery.expectedAssistantId;payloadFingerprint=$delivery.payloadFingerprint;state='Sent';code='ExactOriginalAccepted';mayExecute=$true;observedAt=$now.AddMinutes(-4).ToString('o');proofSource='PromptAck'}
foreach ($proof in 'PromptAck','MessageGet','InboxGet') {
    $receipt.proofSource=$proof
    Check ((Read-WishCorrectionReceipt (Bytes $receipt) $address $delivery $now).state -ceq 'Sent') "historical acceptance $proof"
}
$notSent=Copy-Q2Fixture $receipt;$notSent.state='NotSent';$notSent.code='ExpectedBoundaryNotClear';$notSent.mayExecute=$false;$notSent.proofSource='Journal'
Check ((Read-WishCorrectionReceipt (Bytes $notSent) $address $delivery $now).state -ceq 'NotSent') 'durable known NotSent'
foreach ($state in 'Recorded','Submitting','Unknown') {
    $unknown=Copy-Q2Fixture $receipt;$unknown.state=$state;$unknown.code='Recorded';$unknown.proofSource='Journal'
    Check ((Read-WishCorrectionReceipt (Bytes $unknown) $address $delivery $now).state -ceq 'Unknown') "uncertainty $state"
}
foreach ($field in 'projectId','linkId','sessionId','requestId','nativeMessageId','expectedIdleId','expectedAssistantId','payloadFingerprint','contract') {
    $changed=Copy-Q2Fixture $receipt;$changed.$field='other'
    Deny { Read-WishCorrectionReceipt (Bytes $changed) $address $delivery $now } "receipt tuple $field"
}
foreach ($value in @('true',1,$null,$false)) {
    $changed=Copy-Q2Fixture $receipt;$changed.mayExecute=$value
    Deny { Read-WishCorrectionReceipt (Bytes $changed) $address $delivery $now } 'Sent exact boolean'
}
$changed=Copy-Q2Fixture $notSent;$changed.code='NoRow'
Deny { Read-WishCorrectionReceipt (Bytes $changed) $address $delivery $now } 'absence is not NotSent'
foreach ($json in @('{"x":1,"x":2}','{"a":{"x":1,"x":2}}','{"a":[{"x":1,"x":2}]}','[1]','{"x":NaN}','{"x":1,}')) {
    Deny { $doc=Read-WishCorrectionJson ([Text.Encoding]::UTF8.GetBytes($json));$doc.Dispose() } 'strict bounded object JSON'
}
$doc=Read-WishCorrectionJson ([Text.Encoding]::UTF8.GetBytes('{"A":1,"a":2}'));$doc.Dispose();Check $true 'ordinal duplicate comparison'
Deny { Read-WishCorrectionJson ([byte[]]::new(131073)) } 'byte bound'
Deny { $doc=Read-WishCorrectionJson ([Text.Encoding]::UTF8.GetBytes(('{"x":"'+('a'*16385)+'"}')));$doc.Dispose() } 'string bound'
$phase=New-WishCorrectionHttpPhase
try { $phase.requests=2;Deny { Invoke-WishCorrectionHttp $phase $address Link } 'finite phase request budget before network' } finally { $phase.client.Dispose() }
New-Item -ItemType Directory $Output|Out-Null
@{passed=$true;assertions=$assertions;denials=$denials;httpCalls=0;nativeCalls=0;queueWrites=0;scope='Owner-private typed parsing only; lifecycle/HTTP runtime not yet verified'}|ConvertTo-Json|Set-Content (Join-Path $Output 'result.json') -Encoding utf8
Write-Host "PASS Q2 typed remote helpers: $assertions assertions/$denials denials; no HTTP/queue/native calls."
