$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$root = Join-Path (Get-Location) ('artifacts/trusted-json-generator/' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
$dotnetDirectory = Split-Path -Parent (Get-Command dotnet.exe -ErrorAction Stop).Source
$sdk = Get-ChildItem (Join-Path $dotnetDirectory 'sdk') -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'Roslyn/bincore/csc.dll') -PathType Leaf } | Sort-Object { [Version]$_.Name } -Descending | Select-Object -First 1
$pack = Get-ChildItem (Join-Path $dotnetDirectory 'packs/Microsoft.NETCore.App.Ref') -Directory | Where-Object { $_.Name -like '10.*' } | Sort-Object { [Version]$_.Name } -Descending | Select-Object -First 1
if (-not $sdk -or -not $pack) { throw 'Missing installed Roslyn compiler or .NET10 reference pack.' }
$generator = Join-Path $pack.FullName 'analyzers/dotnet/cs/System.Text.Json.SourceGeneration.dll'
if (-not (Test-Path -LiteralPath $generator -PathType Leaf)) { throw 'Missing fixed System.Text.Json generator from the trusted framework reference pack.' }
$source = Join-Path $root 'Probe.cs'
[IO.File]::WriteAllText($source, @'
using System;
using System.Text.Json;
using System.Text.Json.Serialization;
if (JsonSerializer.IsReflectionEnabledByDefault) throw new Exception("Probe must disable reflection serializer fallback.");
var value = new PrivateRequest("owned", 42);
var text = JsonSerializer.Serialize(value, ProbeJson.Default.PrivateRequest);
if (text != "{\"name\":\"owned\",\"count\":42}" || JsonSerializer.Deserialize(text, ProbeJson.Default.PrivateRequest) != value)
    throw new Exception("Trusted generated JSON metadata did not round-trip the private record.");
Console.WriteLine("PASS trusted framework generator, direct csc, private JSON roundtrip without reflection or project evaluation.");
internal sealed record PrivateRequest(string Name, int Count);
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PrivateRequest))]
internal partial class ProbeJson : JsonSerializerContext;
'@)
$response = Join-Path $root 'compile.rsp'
$arguments = @('/nostdlib+', '/target:exe', '/nullable:enable', '/langversion:14', '/deterministic+', ('/out:"' + (Join-Path $root 'Probe.dll') + '"'), ('/analyzer:"' + $generator + '"'))
$arguments += @(Get-ChildItem (Join-Path $pack.FullName 'ref/net10.0') -Filter '*.dll' | ForEach-Object { '/reference:"' + $_.FullName + '"' })
$arguments += '"' + $source + '"'
[IO.File]::WriteAllLines($response, $arguments)
dotnet (Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll') /noconfig /utf8output "@$response"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
[IO.File]::WriteAllText((Join-Path $root 'Probe.runtimeconfig.json'), '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"},"configProperties":{"System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault":false}}}')
dotnet (Join-Path $root 'Probe.dll')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
[IO.File]::WriteAllText((Join-Path $root 'result.json'), (@{ passed=$true; trustedGenerator=$generator; generatorSha256=(Get-FileHash -LiteralPath $generator).Hash; projectEvaluated=$false; reflectionFallback=$false; productionVerifierChanged=$false } | ConvertTo-Json -Depth 4))
Write-Output "Compile-only boundary probe (not isolated lifecycle verification): $root"
