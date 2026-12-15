param([int]$Runs=3)
$ErrorActionPreference='Stop'
if(-not $env:BOY_SCOUT_VERIFY_SESSION){throw 'Use invoke-verify.ps1; separate child processes only.'}
if($Runs -lt 1 -or $Runs -gt 3){throw 'One to three sequential runs per mode.'}
$root=Join-Path $env:LOCALAPPDATA ('Temp/opencode/collectible-tls-probe-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory((Join-Path $root 'lib'))
[void][IO.Directory]::CreateDirectory((Join-Path $root 'host'))
@'
<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>disable</Nullable></PropertyGroup></Project>
'@ | Set-Content "$root/lib/ProbeLib.csproj" -Encoding utf8
$lines=[Collections.Generic.List[string]]::new()
$lines.Add('namespace ProbeLib; public sealed class Marker { public long Tag=0x5EED; } public static class Tls { [System.ThreadStatic] static object value; public static void Touch()=>value=new object[]{new Marker()}; }')
for($i=0;$i -lt 400;$i++){$lines.Add("public static class H$i { public static object V=new Marker(); }")}
$touch=(0..399 | ForEach-Object {"_ = H$_.V;"}) -join ' '
$check=(0..399 | ForEach-Object {"if (!(H$_.V is Marker m$_ && m$_.Tag == 0x5EED)) bad++;"}) -join ' '
$lines.Add("public static class Probe { public static void TouchAll() { $touch } public static int CountBad() { int bad=0; $check return bad; } }")
$lines | Set-Content "$root/lib/Lib.cs" -Encoding utf8
@'
<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><ServerGarbageCollection>false</ServerGarbageCollection><RuntimeFrameworkVersion>10.0.15</RuntimeFrameworkVersion><RollForward>Disable</RollForward></PropertyGroup></Project>
'@ | Set-Content "$root/host/ProbeHost.csproj" -Encoding utf8
Copy-Item "$PSScriptRoot/Program.cs" "$root/host/Program.cs"
dotnet build "$root/lib/ProbeLib.csproj" -c Release -o "$root/out/lib" --nologo
if($LASTEXITCODE -ne 0){throw 'Probe library build failed.'}
dotnet build "$root/host/ProbeHost.csproj" -c Release -o "$root/out/host" --nologo
if($LASTEXITCODE -ne 0){throw 'Probe host build failed.'}
$results=@()
foreach($mode in @('control','repro')){for($i=1;$i -le $Runs;$i++){
    $start=[Diagnostics.ProcessStartInfo]::new((Get-Command dotnet.exe).Source)
    $start.UseShellExecute=$false;$start.CreateNoWindow=$true;$start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
    foreach($arg in @("$root/out/host/ProbeHost.dll","$root/out/lib/ProbeLib.dll",$mode)){[void]$start.ArgumentList.Add($arg)}
    $process=[Diagnostics.Process]::Start($start);$stdout=$process.StandardOutput.ReadToEndAsync();$stderr=$process.StandardError.ReadToEndAsync()
    $timedOut=-not $process.WaitForExit(30000)
    if($timedOut){$process.Kill($true);$process.WaitForExit()}
    $text=$stdout.GetAwaiter().GetResult();$errorText=$stderr.GetAwaiter().GetResult()
    $row=[ordered]@{Mode=$mode;Run=$i;Exit=$process.ExitCode;TimedOut=$timedOut;Output=$text;Error=$errorText}
    $process.Dispose();$results+=$row;$row | ConvertTo-Json -Compress | Write-Output
}}
[ordered]@{Source='https://github.com/dotnet/runtime/issues/135441';Runtime='10.0.15 (roll-forward disabled)';SeparateProcesses=$true;TodoGraphChanged=$false;Results=$results} | ConvertTo-Json -Depth 6 | Set-Content "$root/result.json" -Encoding utf8
Write-Output "EVIDENCE=$root/result.json"
