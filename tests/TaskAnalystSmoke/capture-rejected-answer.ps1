param([Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
[IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($OutputDirectory)) | Out-Null
$messages = Invoke-RestMethod -Uri 'http://127.0.0.1:5207/api/chats/583a4fbf-4b62-4b4a-b580-b9e3a0914c06/messages?limit=100' -TimeoutSec 20
# HTTP decodes UTF-8 correctly; do not pipe native CLI UTF-8 through Windows PowerShell's OEM decoder.
$answer = @($messages.messages | Where-Object { $_.type -eq 'assistant' -and $_.id -eq 'msg_1f2d5d664001HrUF0yhITHkIq4' })
if ($answer.Count -ne 1 -or -not $answer[0].time.completed -or $answer[0].finish -ne 'stop') { throw 'Pinned original response is unavailable.' }
$text = ($answer[0].content | Where-Object type -eq 'text' | ForEach-Object text) -join ''
$json = $text | ConvertFrom-Json
if ($json.conclusion.Length -ne 8460 -or $null -ne $json.blockedReason) { throw 'Original response shape changed.' }
$destination = Join-Path $OutputDirectory 'packet543-original-answer.json'
if (Test-Path -LiteralPath $destination) { throw 'Do not overwrite captured original.' }
[IO.File]::WriteAllText([IO.Path]::GetFullPath($destination), $text, [Text.UTF8Encoding]::new($false))
$bindingDestination = Join-Path $OutputDirectory 'packet543-bindings.json'
if (Test-Path -LiteralPath $bindingDestination) { throw 'Do not overwrite captured bindings.' }
Copy-Item -LiteralPath 'artifacts/task-analysis-output-repair-installed-20261119/packet543-bindings.json' -Destination $bindingDestination
$old = [IO.File]::ReadAllText([IO.Path]::GetFullPath('artifacts/task-analysis-output-repair-installed-20261119/packet543-original-answer.json'), [Text.Encoding]::UTF8)
$restored = [Text.Encoding]::UTF8.GetString([Text.Encoding]::GetEncoding(866).GetBytes($old))
$correction = @{ correctConclusionCharacters = $json.conclusion.Length; oldCorruptedConclusionCharacters = ($old | ConvertFrom-Json).conclusion.Length
    oldCopyIsExactlyUtf8DecodedAsOem866 = [string]::Equals($restored, $text, [StringComparison]::Ordinal)
    sourceWrites = 0; originalArtifactsOverwritten = $false }
[IO.File]::WriteAllText([IO.Path]::GetFullPath((Join-Path $OutputDirectory 'encoding-correction.json')), ($correction | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
Write-Output 'Captured unchanged real UTF-8 packet543 answer8460 for offline replay; GET-only, no model start.'
