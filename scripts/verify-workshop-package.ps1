param(
    [Parameter(Mandatory=$true)][string]$Snapshot,
    [Parameter(Mandatory=$true)][string]$Output,
    [Parameter(Mandatory=$true)][string]$Contracts,
    [Parameter(Mandatory=$true)][string]$Support,
    [Parameter(Mandatory=$true)][string]$OriginalSource,
    [Parameter(Mandatory=$true)][ValidatePattern('^tg-workshop-[a-f0-9]{32}$')][string]$Container,
    [Parameter(Mandatory=$true)][int]$OwnerPid,
    [Parameter(Mandatory=$true)][long]$OwnerStartedTicks,
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{32}$')][string]$AuthorityNonce
)
$ErrorActionPreference = 'Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Console]::OutputEncoding
$checks = [System.Collections.Generic.List[object]]::new()
$status = 'Failed'
$message = ''
$capabilityBlocked = $false
function Test-Owner {
    $owner = Get-Process -Id $OwnerPid -ErrorAction SilentlyContinue
    return $owner -and $owner.StartTime.ToUniversalTime().Ticks -eq $OwnerStartedTicks
}
function Assert-Owner { if (!(Test-Owner)) { throw 'Verification owner stopped or restarted; no new execution is allowed.' } }
function Request-Authority {
    Assert-Owner
    $phase=[Guid]::NewGuid().ToString('N')
    $request=Join-Path $Output 'authority.request.json'; $permit=Join-Path $Output 'authority.permit.json'
    if (Test-Path -LiteralPath $permit) { [IO.File]::Delete($permit) }
    $temporary=$request + '.' + $phase + '.tmp'
    [IO.File]::WriteAllText($temporary, (@{ nonce=$AuthorityNonce; phase=$phase } | ConvertTo-Json -Compress))
    if (Test-Path -LiteralPath $request) { [IO.File]::Delete($request) }
    [IO.File]::Move($temporary, $request)
    $deadline=[DateTime]::UtcNow.AddSeconds(15)
    do {
        Assert-Owner
        if (Test-Path -LiteralPath $permit) {
            $grant=Get-Content -LiteralPath $permit -Raw | ConvertFrom-Json
            if ($grant.nonce -ceq $AuthorityNonce -and $grant.phase -ceq $phase) {
                [IO.File]::Delete($request); [IO.File]::Delete($permit); return
            }
        }
        if ([DateTime]::UtcNow -gt $deadline) { throw 'Host authority was not confirmed after acquiring the verification lock. No execution allowed.' }
        Start-Sleep -Milliseconds 100
    } while ($true)
}
function Invoke-CompilerTool([string]$File, [string[]]$Arguments, [int]$BlockedExitCode = -1) {
    Assert-Owner
    Request-Authority
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName=$File; $start.UseShellExecute=$false; $start.CreateNoWindow=$true
    $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
    $start.StandardOutputEncoding=[Text.Encoding]::UTF8; $start.StandardErrorEncoding=[Text.Encoding]::UTF8
    # All paths are host-created and cannot contain quotes/control characters.
    # Do not use a shell or a source-provided response/options/config file.
    $start.Arguments=($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $process=[Diagnostics.Process]::Start($start)
    try {
        $deadline=[DateTime]::UtcNow.AddSeconds(60)
        [char[]]$outBuffer=New-Object char[] 4096; [char[]]$errBuffer=New-Object char[] 4096
        $stdout=$process.StandardOutput.ReadAsync($outBuffer,0,$outBuffer.Length)
        $stderr=$process.StandardError.ReadAsync($errBuffer,0,$errBuffer.Length)
        $outDone=$false; $errDone=$false
        # Drain both pipes without ReadToEnd's unbounded allocation. Child tools
        # have explicit pipes on Windows even with CreateNoWindow.
        while (!$process.HasExited -or !$outDone -or !$errDone) {
            if (!$outDone -and $stdout.IsCompleted) {
                $count=$stdout.GetAwaiter().GetResult()
                if ($count -eq 0) { $outDone=$true } else { [Console]::Out.Write($outBuffer,0,$count); $stdout=$process.StandardOutput.ReadAsync($outBuffer,0,$outBuffer.Length) }
            }
            if (!$errDone -and $stderr.IsCompleted) {
                $count=$stderr.GetAwaiter().GetResult()
                if ($count -eq 0) { $errDone=$true } else { [Console]::Error.Write($errBuffer,0,$count); $stderr=$process.StandardError.ReadAsync($errBuffer,0,$errBuffer.Length) }
            }
            if (!(Test-Owner) -or [DateTime]::UtcNow -gt $deadline) { if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }; throw 'Compiler owner stopped or its 60 second budget expired.' }
            Start-Sleep -Milliseconds 20
        }
        if ($BlockedExitCode -ge 0 -and $process.ExitCode -eq $BlockedExitCode) { $script:capabilityBlocked = $true; throw 'Unsupported project input: declared JSON fixture profile/capability is not covered; see trusted preflight diagnostics.' }
        if ($process.ExitCode -ne 0) { throw 'Compilation/data preflight failed; see diagnostics above.' }
    } finally { if (!$process.HasExited) { $process.Kill() }; $process.Dispose() }
}
try {
    Assert-Owner
    [IO.Directory]::CreateDirectory($Output) | Out-Null
    [IO.File]::WriteAllText((Join-Path $Output 'running.marker'), 'Host verifier acquired the normal verification lock.')
    Request-Authority
    $manifest = Get-Content -LiteralPath (Join-Path $Snapshot 'plugin.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    [version]$parsedVersion = $null
    if ($manifest.apiVersion -ne 1 -or $manifest.id -cnotmatch '^[a-z][a-z0-9-]{1,63}$' -or [string]::IsNullOrWhiteSpace($manifest.name) -or ![version]::TryParse($manifest.version, [ref]$parsedVersion)) { throw 'Invalid ABI v1 manifest ID/name/version.' }
    if ($null -eq $manifest.contributions -or $manifest.contributions -isnot [Array]) { throw 'Manifest contributions must be an array.' }
    if (!$manifest.assembly -and @($manifest.contributions).Count -eq 0) { throw 'Empty package: implement backend or UI before verification.' }
    $pluginDependencies = @()
    if ($null -ne $manifest.dependencies) {
        if ($manifest.dependencies -isnot [Array] -or $manifest.dependencies.Count -gt 32) { throw 'Invalid plugin dependencies: expected at most 32 plugin IDs.' }
        $seenDependencies = @{}
        foreach ($dependency in $manifest.dependencies) {
            if ($dependency -isnot [string] -or $dependency -cnotmatch '^[a-z][a-z0-9-]{1,63}$' -or $dependency -ceq $manifest.id -or $seenDependencies.ContainsKey($dependency)) { throw 'Invalid or duplicate plugin dependency ID.' }
            $seenDependencies[$dependency] = $true
            $pluginDependencies += $dependency
        }
    }
    $isIsolated = $false
    if ('runtimeMode' -cin @($manifest.PSObject.Properties.Name)) {
        if ($manifest.runtimeMode -cnotin @('startup', 'isolated-v1')) { throw 'Unsupported project input: invalid runtimeMode.' }
        $isIsolated = $manifest.runtimeMode -ceq 'isolated-v1'
    }
    $exports = @()
    if ('exports' -cin @($manifest.PSObject.Properties.Name)) {
        if ($manifest.exports -isnot [Array] -or @($manifest.exports | Where-Object { $_ -isnot [string] -or $_ -cnotin @('assignment-guard','application-launch-engine','application-launch-provider','development-chat-feature','worktree-mutation-guard-v1') }).Count -or
            @($manifest.exports | Select-Object -Unique).Count -ne $manifest.exports.Count) { throw 'Invalid exports: use unique supported capability IDs.' }
        $exports = @($manifest.exports)
        if (-not $isIsolated -and $exports.Count) { throw 'Unsupported project input: nonempty exports require isolated-v1; startup exports are not supported.' }
    }
    if ($isIsolated -and -not $manifest.assembly) { throw 'Invalid isolated-v1 package: backend assembly is required.' }
    if ($manifest.assembly -and -not $isIsolated) { throw 'Backend lifecycle required: explicitly declare runtimeMode=isolated-v1. The removed startup/root-DI backend path is not executed; preserve source/data and prepare its private lifecycle.' }
    $tabElements = @{}
    foreach ($item in $manifest.contributions) {
        if ($item.slot -cnotmatch '^[a-z][a-z0-9.-]{1,79}$' -or $item.element -cnotmatch '^[a-z][a-z0-9]*-[a-z0-9-]+$') { throw 'Invalid UI slot/element.' }
        if ($item.slot -cin @('worktree.tab','project.tab','worktree.panel')) {
            $slotElement = $item.slot + ':' + $item.element
            if ([string]::IsNullOrWhiteSpace($item.title) -or $item.title.Length -gt 80 -or $item.title -ne $item.title.Trim() -or $item.title -match '\p{Cc}' -or $tabElements.ContainsKey($slotElement)) { throw 'Project/worktree tabs and worktree panels need distinct elements per slot and readable titles up to 80 characters.' }
            $tabElements[$slotElement]=$true
        }
    }
    # The SAME trusted parser as runtime/install validates declarations as data, even
    # for UI-only or compile-only packages. Do not duplicate a permissive PS schema.
    # Fixed framework refs + fixed host source only; NEVER compile a source-provided
    # validator, execute its project, or load its plugin DLL on the host.
    if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Missing .NET SDK for trusted manifest data preflight.' }
    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    $dotnetHome = Split-Path -Parent $dotnet
    $preflightSdk = Get-ChildItem -LiteralPath (Join-Path $dotnetHome 'sdk') -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'Roslyn/bincore/csc.dll') -PathType Leaf } | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    $preflightPack = Get-ChildItem -LiteralPath (Join-Path $dotnetHome 'packs/Microsoft.NETCore.App.Ref') -Directory | Where-Object { $_.Name -like '10.*' } | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    $preflightAspPack = Get-ChildItem -LiteralPath (Join-Path $dotnetHome 'packs/Microsoft.AspNetCore.App.Ref') -Directory | Where-Object { $_.Name -like '10.*' } | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$preflightSdk -or !$preflightPack -or !$preflightAspPack) { throw 'Missing .NET10 compiler or NETCore/ASP.NET Core reference packs for trusted manifest data preflight.' }
    $preflightSource = Join-Path $Output 'HostManifestPreflight.cs'
    [IO.File]::WriteAllText($preflightSource, 'using System; using System.IO; using System.Linq; using System.Collections.Generic; using System.Text.Json.Nodes; using TodoGraph.Plugins.Host; using TodoGraph.Api.Workshop; try { var manifest = File.ReadAllText(Path.Combine(args[0], "plugin.json")); PluginPublicApiDeclaration.ValidateManifest(manifest); var profile = WorkshopPublicReadFixture.Load(args[0], JsonNode.Parse(manifest)!["id"]!.GetValue<string>(), PluginPublicApiDeclaration.ValidateManifest, PluginPublicApiDeclaration.Bind); var guard = WorkshopAssignmentGuardFixture.Load(args[0]); File.WriteAllText(args[1], new JsonObject { ["fixture"] = profile?.RelativeFile, ["assignmentGuard"] = guard is not null }.ToJsonString()); Console.WriteLine("PASS trusted data-only canonical metadata / bounded JSON fixture validation."); } catch (NotSupportedException error) { Console.Error.WriteLine(error.Message); Environment.ExitCode = 3; }')
    # Supply globals separately: the canonical validator normally receives implicit usings.
    $preflightGlobals = Join-Path $Output 'HostManifestGlobals.cs'
    [IO.File]::WriteAllText($preflightGlobals, 'global using System; global using System.IO; global using System.Linq; global using System.Collections.Generic;')
    $preflightRsp = Join-Path $Output 'manifest-preflight.rsp'
    $preflightRefs = @(foreach ($pack in @($preflightPack, $preflightAspPack)) {
        Get-ChildItem -LiteralPath (Join-Path $pack.FullName 'ref/net10.0') -Filter '*.dll' | ForEach-Object { '/reference:"' + $_.FullName + '"' }
    })
    $validator = Join-Path $PSScriptRoot '../src/Plugins/Host/PluginPublicApiDeclaration.cs'
    $slotsValidator = Join-Path $PSScriptRoot '../src/Plugins/Host/PluginUiSlots.cs'
    $launchPresentationValidator = Join-Path $PSScriptRoot '../src/Plugins/Host/ApplicationLaunchPresentationContracts.cs'
    $launchCommandsValidator = Join-Path $PSScriptRoot '../src/Plugins/Host/ApplicationLaunchCommandContracts.cs'
    $releaseMetadataValidator = Join-Path $PSScriptRoot '../src/Plugins/Host/PluginReleaseMetadata.cs'
    $metadataSources = @($validator, $slotsValidator, $launchPresentationValidator, $launchCommandsValidator, $releaseMetadataValidator) | ForEach-Object { '"' + $_ + '"' }
    $fixtureParser = Join-Path $PSScriptRoot '../src/TodoGraph.Api/Workshop/WorkshopPublicReadFixture.cs'
    $guardParser = Join-Path $PSScriptRoot '../src/TodoGraph.Api/Workshop/WorkshopAssignmentGuardFixture.cs'
    Copy-Item -LiteralPath $Contracts -Destination (Join-Path $Output 'ModuleContracts.dll')
    [IO.File]::WriteAllLines($preflightRsp, @('/nostdlib+','/target:exe','/nullable:enable','/langversion:14',('/out:"' + (Join-Path $Output 'WorkshopManifestPreflight.dll') + '"'),('/reference:"' + $Contracts + '"')) + $preflightRefs + $metadataSources + @(('"' + $preflightSource + '"'),('"' + $preflightGlobals + '"'),('"' + $fixtureParser + '"'),('"' + $guardParser + '"')))
    Invoke-CompilerTool $dotnet @((Join-Path $preflightSdk.FullName 'Roslyn/bincore/csc.dll'), '/noconfig', '/utf8output', "@$preflightRsp")
    [IO.File]::WriteAllText((Join-Path $Output 'WorkshopManifestPreflight.runtimeconfig.json'), '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.AspNetCore.App","version":"10.0.0"}}}')
    $profileSummary = Join-Path $Output 'public-read-profile.json'
    Invoke-CompilerTool $dotnet @((Join-Path $Output 'WorkshopManifestPreflight.dll'), $Snapshot, $profileSummary) 3
    $checks.Add(@{ name='Canonical public API declaration data preflight'; passed=$true })
    $profiles = Get-Content -LiteralPath $profileSummary -Raw -Encoding UTF8 | ConvertFrom-Json
    $fixtureRelative = $profiles.fixture
    $guardCovered = $profiles.assignmentGuard -eq $true -and $exports.Count -eq 1 -and $exports[0] -ceq 'assignment-guard'
    $runtimeCovered = $pluginDependencies.Count -eq 0 -and ($exports.Count -eq 0 -or $guardCovered)
    if ($fixtureRelative -and !$manifest.assembly) { throw 'Public-read integration profile requires a real isolated backend consumer; UI compilation cannot prove SDK calls.' }
    Copy-Item -LiteralPath (Join-Path $Snapshot 'plugin.json') -Destination (Join-Path $Output 'plugin.json')
    if (@($manifest.contributions).Count -gt 0) {
        if (!(Get-Command node -ErrorAction SilentlyContinue)) { throw 'Missing Node.js for host UI compilation.' }
        Invoke-CompilerTool (Get-Command node -ErrorAction Stop).Source @((Join-Path $PSScriptRoot 'verify-workshop-ui.mjs'), $Snapshot, $Output, $OriginalSource)
        $checks.Add(@{ name='UI bundle'; passed=$true })
    }
    if ($manifest.assembly) {
        if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Missing .NET SDK for host compilation.' }
        if ($manifest.assembly -cnotmatch '^[A-Za-z][A-Za-z0-9_.-]*\.dll$' -or $manifest.assembly -in @('ModuleContracts.dll','PluginSupport.dll','WorkshopSmoke.dll','WorkshopManifestPreflight.dll','TodoGraph.Plugins.Host.dll','McMaster.NETCore.Plugins.dll')) { throw 'Use a local, distinct backend DLL name.' }
        # Parse project declarations as DATA. Never evaluate MSBuild, imports, targets,
        # author-supplied analyzers/generators, NuGet restore or compiler options.
        # Only the fixed installed framework System.Text.Json generator below is allowed.
        foreach ($project in Get-ChildItem -LiteralPath $Snapshot -Recurse -Filter '*.csproj') {
            $settings = [Xml.XmlReaderSettings]::new(); $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit; $settings.XmlResolver = $null
            $reader = [Xml.XmlReader]::Create($project.FullName, $settings)
            try { $xml = [Xml.XmlDocument]::new(); $xml.XmlResolver=$null; $xml.Load($reader) } finally { $reader.Dispose() }
            if ($xml.DocumentElement.Name -ne 'Project' -or $xml.Project.Sdk -notin @('Microsoft.NET.Sdk','Microsoft.NET.Sdk.Web') -or @($xml.DocumentElement.Attributes | Where-Object { $_.Name -ne 'Sdk' }).Count -gt 0) { throw 'Only standard .NET SDK declarations are supported.' }
            foreach ($group in $xml.DocumentElement.ChildNodes | Where-Object { $_ -is [Xml.XmlElement] }) {
                if ($group.Name -notin @('PropertyGroup','ItemGroup') -or $group.HasAttributes) { throw "Unsupported build declaration: $($group.Name). No project hooks were executed." }
                foreach ($item in $group.ChildNodes | Where-Object { $_ -is [Xml.XmlElement] }) {
                    if ($group.Name -eq 'PropertyGroup') {
                        if ($item.Name -notin @('TargetFramework','ImplicitUsings','Nullable','AssemblyName','RootNamespace','IsPackable') -or $item.HasAttributes) { throw "Unsupported project property: $($item.Name)" }
                        # Packaging metadata is inert here: no project evaluation or
                        # pack target is ever invoked, even when literal true.
                        if ($item.Name -eq 'IsPackable' -and $item.InnerText -notmatch '^(?i:true|false)$') { throw 'IsPackable requires a literal true/false; MSBuild evaluation is not supported.' }
                        if ($item.Name -eq 'TargetFramework' -and $item.InnerText -ne 'net10.0') { throw 'Only net10.0 is supported.' }
                        if ($item.Name -in @('ImplicitUsings','Nullable') -and $item.InnerText -ne 'enable') { throw 'Only enabled implicit usings/nullable are supported by this bounded compiler.' }
                        if ($item.Name -eq 'AssemblyName' -and ($item.InnerText + '.dll') -cne $manifest.assembly) { throw 'AssemblyName must match manifest assembly.' }
                    } elseif ($item.Name -in @('Analyzer','AnalyzerConfigFiles','AdditionalFiles')) {
                        throw "Forbidden project input: $($item.Name). Author-supplied generators/analyzers or their configuration are not executed."
                    } elseif ($item.Name -ceq 'Reference') {
                        # Recognize ONLY the public host SDK declaration as an alias.
                        # Never expand/read HintPath: Roslyn still gets the fixed host
                        # Contracts/Support paths supplied below, not source-owned DLLs.
                        $metadata = @($item.ChildNodes | Where-Object { $_ -is [Xml.XmlElement] })
                        $hint = @($metadata | Where-Object { $_.Name -ceq 'HintPath' })
                        $private = @($metadata | Where-Object { $_.Name -ceq 'Private' })
                        if ($item.Attributes.Count -ne 1 -or $item.Attributes[0].Name -cne 'Include' -or
                            $item.Include -cnotin @('ModuleContracts','PluginSupport') -or $metadata.Count -ne 2 -or
                            $hint.Count -ne 1 -or $private.Count -ne 1 -or
                            @($metadata | Where-Object { $_.HasAttributes -or @($_.ChildNodes | Where-Object { $_ -is [Xml.XmlElement] }).Count }).Count -or
                            $hint[0].InnerText.Replace('\','/') -cne ('$(TodoGraphSdkDirectory)/' + $item.Include + '.dll') -or $private[0].InnerText -cne 'false') {
                            throw 'Unsupported SDK Reference: only fixed host ModuleContracts/PluginSupport declarations are supported; HintPath is never evaluated.'
                        }
                        continue
                    } elseif ($item.Name -ceq 'None') {
                        # Inert publication metadata; no file selection/copy, project
                        # evaluation or packaging target is driven by this declaration.
                        $metadata = @($item.ChildNodes | Where-Object { $_ -is [Xml.XmlElement] })
                        $paths = @(([string]$item.Update).Replace('\','/').Split(';'))
                        if ($item.Attributes.Count -ne 2 -or @($item.Attributes | Where-Object { $_.Name -cnotin @('Update','CopyToPublishDirectory') }).Count -or
                            $item.CopyToPublishDirectory -cnotin @('PreserveNewest','Never') -or
                            $metadata.Count -ne 0 -or $item.Update -cnotmatch '^[A-Za-z0-9_.*?\\/;-]+$' -or
                            @($paths | Where-Object { [string]::IsNullOrEmpty($_) -or $_.StartsWith('/') -or @($_.Split('/') | Where-Object { $_ -eq '..' }).Count }).Count) {
                            throw 'Unsupported publication metadata: None must use literal package-relative Update paths, fixed CopyToPublishDirectory metadata and no children.'
                        }
                        continue
                    } elseif (!(($item.Name -eq 'FrameworkReference' -and $item.Include -eq 'Microsoft.AspNetCore.App') -or
                        ($item.Name -eq 'ProjectReference' -and $item.Include -match '(^|[/\\])(ModuleContracts|PluginSupport)\.csproj$'))) {
                        throw "Unsupported project input: $($item.Name). Dependencies are not installed or executed."
                    }
                    if (@($item.ChildNodes | Where-Object { $_ -is [Xml.XmlElement] }).Count -gt 0 -or @($item.Attributes | Where-Object { $_.Name -ne 'Include' }).Count -gt 0) { throw "Unsupported project metadata: $($item.Name)" }
                }
            }
        }
        $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
        $dotnetHome = Split-Path -Parent $dotnet
        $compiler = Get-ChildItem -LiteralPath (Join-Path $dotnetHome 'sdk') -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'Roslyn/bincore/csc.dll') -PathType Leaf } | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
        if (-not $compiler) { throw 'Missing installed Roslyn compiler.' }
        $csc = Join-Path $compiler.FullName 'Roslyn/bincore/csc.dll'
        $references = @()
        $referenceNames = @{}
        $jsonGenerator = $null
        foreach ($pack in @('Microsoft.NETCore.App.Ref','Microsoft.AspNetCore.App.Ref')) {
            $version = Get-ChildItem -LiteralPath (Join-Path $dotnetHome "packs/$pack") -Directory | Where-Object { $_.Name -like '10.*' } | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
            if (!$version) { throw "Missing .NET10 reference pack: $pack" }
            if ($pack -ceq 'Microsoft.NETCore.App.Ref') { $jsonGenerator = Join-Path $version.FullName 'analyzers/dotnet/cs/System.Text.Json.SourceGeneration.dll' }
            foreach ($reference in Get-ChildItem -LiteralPath (Join-Path $version.FullName 'ref/net10.0') -Filter '*.dll') {
                if (!$referenceNames.ContainsKey($reference.Name)) { $references += '/reference:"' + $reference.FullName + '"'; $referenceNames[$reference.Name]=$true }
            }
        }
        if (-not (Test-Path -LiteralPath $jsonGenerator -PathType Leaf)) { throw 'Missing fixed .NET10 System.Text.Json source generator.' }
        foreach ($file in @($Contracts,$Support)) { Copy-Item -LiteralPath $file -Destination (Join-Path $Output ([IO.Path]::GetFileName($file))); $references += '/reference:"' + $file + '"' }
        $global = Join-Path $Output 'HostGlobalUsings.cs'
        [IO.File]::WriteAllText($global, 'global using System; global using System.Collections.Generic; global using System.IO; global using System.Linq; global using System.Net.Http; global using System.Threading; global using System.Threading.Tasks; global using Microsoft.AspNetCore.Builder; global using Microsoft.AspNetCore.Http; global using Microsoft.AspNetCore.Routing; global using Microsoft.Extensions.DependencyInjection; global using Microsoft.Extensions.Hosting; global using Microsoft.Extensions.Logging;')
        $sources = @(Get-ChildItem -LiteralPath $Snapshot -Recurse -Filter '*.cs' | ForEach-Object { '"' + $_.FullName + '"' })
        if ($sources.Count -eq 0) { throw 'Backend source files are missing.' }
        $response = Join-Path $Output 'compile.rsp'
        [IO.File]::WriteAllLines($response, @('/nostdlib+','/target:library','/nullable:enable','/langversion:14','/deterministic+',('/analyzer:"' + $jsonGenerator + '"'),('/out:"' + (Join-Path $Output $manifest.assembly) + '"')) + $references + @('"' + $global + '"') + $sources)
        Invoke-CompilerTool $dotnet @($csc, '/noconfig', '/utf8output', "@$response")
        $checks.Add(@{ name='Backend compile (no project execution)'; passed=$true })
        # Dependencies are metadata, not authority to load their DLLs/services.
        # Compile against fixed host contracts only. A partial result never starts
        # a container, dependency code, application script or HTTP assertion.
        if ($runtimeCovered) {
        if (!(Get-Command docker -ErrorAction SilentlyContinue)) { throw 'Missing Docker for isolated backend checks.' }
        if ($Output.Contains(',')) { throw 'Missing supported local snapshot path: Docker mount paths cannot contain commas.' }
        $endpoint = if ($env:DOCKER_HOST) { $env:DOCKER_HOST } else { ((& docker context inspect --format '{{json .Endpoints}}') | ConvertFrom-Json).docker.Host }
        if (!$endpoint -or $endpoint -notmatch '^npipe:/{2,4}\./pipe/') { throw 'Missing supported local Docker context. Remote Docker endpoints are not allowed by this verifier.' }
        $env:DOCKER_HOST=$endpoint
        Remove-Item Env:DOCKER_CONTEXT -ErrorAction SilentlyContinue
        $smoke = Join-Path $Output 'smoke.rsp'
        $smokeReferences = @($references)
        $harness = 'workshop-isolated-smoke.cs'
        foreach ($name in @('TodoGraph.Plugins.Host.dll','McMaster.NETCore.Plugins.dll')) {
                $trusted = Join-Path ([IO.Path]::GetDirectoryName($Contracts)) $name
                if (-not (Test-Path -LiteralPath $trusted -PathType Leaf)) { throw "Missing trusted host lifecycle fixture dependency: $name" }
                Copy-Item -LiteralPath $trusted -Destination (Join-Path $Output $name)
                $smokeReferences += '/reference:"' + $trusted + '"'
        }
        [IO.File]::WriteAllLines($smoke, @('/nostdlib+','/target:exe','/nullable:enable','/langversion:14',('/out:"' + (Join-Path $Output 'WorkshopSmoke.dll') + '"')) + $smokeReferences + $metadataSources + @(('"' + (Join-Path $PSScriptRoot $harness) + '"'),('"' + $global + '"'),('"' + $fixtureParser + '"'),('"' + $guardParser + '"')))
        Invoke-CompilerTool $dotnet @($csc, '/noconfig', '/utf8output', "@$smoke")
        [IO.File]::WriteAllText((Join-Path $Output 'WorkshopSmoke.runtimeconfig.json'), '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.AspNetCore.App","version":"10.0.0"}}}')
        $requests = Join-Path $Snapshot 'workshop.checks.json'
        if (Test-Path -LiteralPath $requests) { Copy-Item -LiteralPath $requests -Destination (Join-Path $Output 'workshop.checks.json') }
        if ($fixtureRelative) {
            # Path and JSON contents were bounded by the trusted parser; only snapshot data is mounted.
            $fixtureOutput = Join-Path $Output $fixtureRelative
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($fixtureOutput)) | Out-Null
            Copy-Item -LiteralPath (Join-Path $Snapshot $fixtureRelative) -Destination $fixtureOutput
        }
        # No pull, host network, writable host mount, Docker socket, credentials or arbitrary command.
        & docker image inspect mcr.microsoft.com/dotnet/aspnet:10.0 --format '{{.Id}}'
        if ($LASTEXITCODE -ne 0) { throw 'Missing local mcr.microsoft.com/dotnet/aspnet:10.0 image or unavailable Docker. Configure the dependency explicitly.' }
        try {
            Assert-Owner
            Request-Authority
            [IO.File]::WriteAllText((Join-Path $Output 'engine.json'), (@{ endpoint=$endpoint; container=$Container } | ConvertTo-Json -Compress))
            & docker run --detach --pull=never --name $Container --network none --read-only --user '65534:65534' --cap-drop ALL --security-opt no-new-privileges --pids-limit 128 --memory 512m --cpus 1 --tmpfs '/tmp:rw,noexec,nosuid,size=64m' --mount "type=bind,source=$Output,target=/checks,readonly" --workdir /tmp --env DOTNET_EnableDiagnostics=0 --env DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 --env ASPNETCORE_ENVIRONMENT=Production mcr.microsoft.com/dotnet/aspnet:10.0 dotnet /checks/WorkshopSmoke.dll
            if ($LASTEXITCODE -ne 0) { throw 'Could not start the isolated fixture.' }
            $deadline = [DateTime]::UtcNow.AddSeconds(45)
            do {
                $running = & docker inspect --format '{{.State.Running}}' $Container
                if ($LASTEXITCODE -ne 0) { throw 'Container state is unknown.' }
                if ($running -ne 'true') { break }
                Assert-Owner
                if ([DateTime]::UtcNow -gt $deadline) { throw 'Isolated backend smoke exceeded 45 seconds.' }
                Start-Sleep -Milliseconds 500
            } while ($true)
            & docker logs $Container
            $code = & docker inspect --format '{{.State.ExitCode}}' $Container
            if ($LASTEXITCODE -ne 0 -or $code -ne '0') { throw 'Isolated backend smoke failed; see diagnostics above.' }
        } finally { & docker rm -f $Container 2>$null | Out-Null }
        $checks.Add(@{ name='Docker: isolated-v1 private host, HTTP, worker drain, six collected generations'; passed=$true })
        if ($guardCovered) { $checks.Add(@{ name='Docker: assignment-guard-v1 host proxy, both phases, ownership/disabled/misaddress, retained tasks/errors and six collected generations'; passed=$true }) }
        if ($fixtureRelative) { $checks.Add(@{ name='Docker: guarded public-read-json-v1 SDK integration with declarative synthetic contract fixture (not real provider/business E2E)'; passed=$true }) }
        }
    }
    if (-not $runtimeCovered) {
        $status='Partial'; $message='Supported compilation completed; dependency/capability runtime, startup and HTTP assertions were not checked. Dependencies: ' + ($pluginDependencies -join ', ') + '; exports: ' + ($exports -join ', ') + '. A separate supported fixture is required; generic Linux checks do not prove native process/handle leases.'
    } else {
        $status='Passed'; $message='Supported compilation and isolated backend checks passed. This is not installation, human acceptance, full UI/E2E coverage or proof of arbitrary project-specific behavior.'
    }
} catch { $message=$_.Exception.Message; if ($message -match '^(Missing |Unsupported project input:|Only net10|External plugin dependencies)') { $status='Blocked' }; Write-Output $message }
finally {
    $limits = @('No project hooks, dependency installation or host execution of plugin code.', 'UI is compiled, not browser-tested. Declare backend HTTP assertions in workshop.checks.json; unrelated user scenarios remain unverified.')
    if ($guardCovered) { $limits += 'Assignment guard profile uses declared synthetic requests only; no business storage setup, real session submission, Git/rebase or native process scenario is verified. HTTP behavior is checked only when requests are declared.' }
    @{ status=$status; message=$message; capabilityBlocked=$capabilityBlocked; dependencies=@($pluginDependencies); checks=@($checks.ToArray()); limits=$limits } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $Output 'verification.json') -Encoding UTF8
}
if ($status -ne 'Passed') { exit 1 }
