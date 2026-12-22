#requires -Version 7.5
param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION -or (Test-Path $Output)) { throw 'Use verify and fresh private output' }
. "$PSScriptRoot/../scripts/wish-correction-remote.ps1"
Add-Type -TypeDefinition @'
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
public sealed class WishQ2InertHandler : HttpMessageHandler {
    public int Count;
    public string LastUri="", LastMethod="", LastBody="";
    public bool Cancellable;
    public string Payload="{\"ok\":true}";
    public HttpStatusCode Code=HttpStatusCode.OK;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
        Count++; LastUri=request.RequestUri.AbsoluteUri; LastMethod=request.Method.Method;
        LastBody=request.Content==null ? "" : request.Content.ReadAsStringAsync(token).GetAwaiter().GetResult();
        Cancellable=token.CanBeCanceled; token.ThrowIfCancellationRequested();
        var response=new HttpResponseMessage(Code) { Content=new StringContent(Payload) };
        if ((int)Code==302) response.Headers.Location=new Uri("http://example.invalid/never-follow");
        return Task.FromResult(response);
    }
}
'@
$checks=0;$denials=0
function Check($Ok,[string]$Name){if(!$Ok){throw $Name};$script:checks++}
function Deny([scriptblock]$Action,[string]$Name){$failed=$false;try{& $Action|Out-Null}catch{$failed=$true};Check $failed $Name;$script:denials++}
$address=[pscustomobject]@{projectId='12345678-9abc-4def-8123-456789abcdef';externalLinkId='23456789-abcd-4ef0-9234-56789abcdef0'}
$delivery=[pscustomobject]@{requestId='3456789a-bcde-4f01-a345-6789abcdef01';text="Юникод`nexact\text";expectedIdleId='msg_idle';expectedAssistantId='msg_assistant'}
$handler=New-WishCorrectionHttpHandler
try {Check (!$handler.AllowAutoRedirect -and !$handler.UseProxy -and !$handler.UseCookies) 'production handler disables redirects/proxy/cookies'} finally{$handler.Dispose()}
$handler=[WishQ2InertHandler]::new();$client=[Net.Http.HttpClient]::new($handler)
$phase=[pscustomobject]@{client=$client;clock=[Diagnostics.Stopwatch]::StartNew();requests=0}
try {
    $result=Invoke-WishCorrectionHttp $phase $address Facts
    Check ($handler.LastUri -ceq "http://127.0.0.1:5207/api/plugins/development-chat/projects/$($address.projectId)/external/links/$($address.externalLinkId)/workturn-facts" -and $handler.LastMethod -ceq 'GET' -and $handler.Cancellable) 'fixed public URI, GET, cancellable finite request'
    Check ([Text.Encoding]::UTF8.GetString($result.bytes) -ceq '{"ok":true}') 'bounded actual HttpClient response bytes'
    $null=Invoke-WishCorrectionHttp $phase $address Submit $delivery
    $body=$handler.LastBody|ConvertFrom-Json
    Check ($handler.LastMethod -ceq 'POST' -and $body.requestId -ceq $delivery.requestId -and $body.text -ceq $delivery.text -and $body.expectedIdleId -ceq $delivery.expectedIdleId -and $body.expectedAssistantId -ceq $delivery.expectedAssistantId -and @($body.PSObject.Properties).Count -eq 4) 'exact stored body four fields, no supplied facts/proof'
    Deny {Invoke-WishCorrectionHttp $phase $address Receipt $delivery} 'third request rejected before handler'
    Check ($handler.Count -eq 2) 'bounded sequential phase'
    $phase.requests=0;$phase.clock=[pscustomobject]@{Elapsed=[TimeSpan]::FromSeconds(66)}
    Deny {Invoke-WishCorrectionHttp $phase $address Link} 'expired phase no HTTP'
    Check ($handler.Count -eq 2) 'expired phase never reaches handler'
    $phase.clock=[Diagnostics.Stopwatch]::StartNew();$phase.requests=0;$handler.Code=[Net.HttpStatusCode]::Found
    Deny {Invoke-WishCorrectionHttp $phase $address Link} 'redirect is Unknown, never followed'
    Check ($handler.Count -eq 3) 'redirect exactly one inert exchange'
    $phase.requests=0;$handler.Code=[Net.HttpStatusCode]::OK;$handler.Payload='x'*131073
    Deny {Invoke-WishCorrectionHttp $phase $address Link} 'response byte bound enforced'
    $phase.requests=0;$handler.Code=[Net.HttpStatusCode]::NotFound;$handler.Payload='{}'
    Deny {Invoke-WishCorrectionHttp $phase $address Receipt $delivery} '404 not NotSent'
    $bad=[pscustomobject]@{projectId='http://example.invalid';externalLinkId=$address.externalLinkId};$before=$handler.Count
    Deny {Invoke-WishCorrectionHttp $phase $bad Link} 'non-GUID addressing refused'
    Check ($handler.Count -eq $before) 'invalid address never reaches handler'
} finally {$client.Dispose()}
New-Item -ItemType Directory $Output|Out-Null
@{passed=$true;assertions=$checks;denials=$denials;realNetworkCalls=0;nativeCalls=0;handler='inert HttpMessageHandler through actual HttpClient/owner helper'}|ConvertTo-Json|Set-Content "$Output/result.json" -Encoding utf8
Write-Host "PASS Q2 HTTP helper: $checks assertions/$denials denials; actual HttpClient, inert handler, no network."
$global:LASTEXITCODE=0
