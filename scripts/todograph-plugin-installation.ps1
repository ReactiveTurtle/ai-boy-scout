# Called by the standard updater under update -> build/test locks. Does not execute package code.
function Assert-TodoGraphPlainPluginPath([string]$Path) {
    for ($current = [IO.Path]::GetFullPath($Path); $current; $current = [IO.Path]::GetDirectoryName($current)) {
        if ((Test-Path -LiteralPath $current) -and
            ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Reparse points are not supported in a plugin package path: $current"
        }
    }
}

function Get-TodoGraphPluginFiles([string]$Directory) {
    Assert-TodoGraphPlainPluginPath $Directory
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($Directory)
    $files = [Collections.Generic.List[string]]::new()
    $count = 0
    [long]$bytes = 0
    while ($pending.Count) {
        foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($pending.Pop())) {
            $count++
            if ($count -gt 4096) { throw 'Plugin package has more than 4096 entries.' }
            $attributes = [IO.File]::GetAttributes($entry)
            if ($attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point in plugin package: $entry" }
            if ($attributes -band [IO.FileAttributes]::Directory) { $pending.Push($entry) }
            else {
                $bytes += ([IO.FileInfo]$entry).Length
                if ($bytes -gt 268435456) { throw 'Plugin package is larger than 256 MiB.' }
                $files.Add($entry)
            }
        }
    }
    return $files.ToArray() | Sort-Object
}

function Get-TodoGraphPluginHash([string]$Directory, [string[]]$Files) {
    $hash = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
    try {
        foreach ($file in $Files) {
            $relative = $file.Substring($Directory.TrimEnd('\', '/').Length + 1).Replace('\', '/')
            $hash.AppendData([Text.Encoding]::UTF8.GetBytes($relative + "`n"))
            $contentHash = [Security.Cryptography.SHA256]::Create()
            try { $hash.AppendData($contentHash.ComputeHash([IO.File]::ReadAllBytes($file))) }
            finally { $contentHash.Dispose() }
        }
        return ([BitConverter]::ToString($hash.GetHashAndReset())).Replace('-', '').ToLowerInvariant()
    } finally { $hash.Dispose() }
}

function Assert-TodoGraphPluginPublicApi([string]$Json, $Manifest) {
    # JSON is parsed first, then tokens are inspected for duplicate object keys. ConvertFrom-Json
    # alone can silently keep only the last duplicate; no executable package code is loaded here.
    $objects = [Collections.Generic.Stack[object]]::new()
    foreach ($token in [regex]::Matches($Json, '"(?:[^"\\]|\\.)*"|[{}\[\]]')) {
        if ($token.Value -ceq '{') { $objects.Push([Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)) }
        elseif ($token.Value -ceq '[') { $objects.Push($null) }
        elseif ($token.Value -in @('}', ']')) { $null = $objects.Pop() }
        elseif ($objects.Count -gt 0 -and $null -ne $objects.Peek() -and $Json.Substring($token.Index + $token.Length) -match '^\s*:') {
            $name = ConvertFrom-Json ('[' + $token.Value + ']')
            if (-not $objects.Peek().Add([string]$name)) { throw "Duplicate JSON property: $name" }
        }
    }
    if ('api' -cnotin @($Manifest.PSObject.Properties.Name)) { return }
    function Fields($Value, [string[]]$Allowed) {
        if ($Value -isnot [pscustomobject]) { throw 'API metadata must be an object, not null.' }
        foreach ($property in $Value.PSObject.Properties.Name) { if ($property -cnotin $Allowed) { throw "Unknown API metadata field: $property" } }
    }
    function Text($Value, [string]$Name, [int]$Limit) {
        $text = $Value.$Name
        if ($text -isnot [string] -or [string]::IsNullOrWhiteSpace($text) -or $text.Length -gt $Limit -or $text -cne $text.Trim() -or $text -match '[\x00-\x1f\x7f-\x9f]') { throw "Invalid API text: $Name" }
        return $text
    }
    function BoundedArray($Value, [string]$Name, [int]$Limit) {
        $array = $Value.$Name
        if ($array -isnot [Array] -or $array.Count -gt $Limit) { throw "Invalid API array: $Name" }
        return ,$array
    }
    function Schema($Value, [int]$Depth = 0) {
        if ($Depth -gt 8) { throw 'API schema nesting exceeds 8.' }
        Fields $Value @('type','description','properties','required','items','enum','format','additionalProperties')
        $type = Text $Value 'type' 16
        if ($type -cnotin @('object','array','string','integer','number','boolean','null')) { throw 'Unsupported API schema type.' }
        if ('description' -cin @($Value.PSObject.Properties.Name)) { $null = Text $Value 'description' 4000 }
        if ('format' -cin @($Value.PSObject.Properties.Name)) { $null = Text $Value 'format' 80 }
        if ('properties' -cin @($Value.PSObject.Properties.Name)) {
            if ($type -cne 'object' -or $Value.properties -isnot [pscustomobject] -or @($Value.properties.PSObject.Properties).Count -gt 64) { throw 'Invalid API schema properties.' }
            foreach ($property in $Value.properties.PSObject.Properties) {
                if ($property.Name.Length -eq 0 -or $property.Name.Length -gt 128 -or $property.Name -match '[\x00-\x1f\x7f-\x9f]') { throw 'Invalid API schema property name.' }
                Schema $property.Value ($Depth + 1)
            }
        }
        if ('required' -cin @($Value.PSObject.Properties.Name)) {
            if ($type -cne 'object') { throw 'API schema required belongs to object.' }
            $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            foreach ($name in (BoundedArray $Value 'required' 64)) {
                if ($name -isnot [string] -or -not $names.Add($name) -or $name -cnotin @($Value.properties.PSObject.Properties.Name)) { throw 'Invalid required API schema property.' }
            }
        }
        if ('items' -cin @($Value.PSObject.Properties.Name)) {
            if ($type -cne 'array') { throw 'API schema items belongs to array.' }; Schema $Value.items ($Depth + 1)
        } elseif ($type -ceq 'array') { throw 'Array API schema requires items.' }
        if ('additionalProperties' -cin @($Value.PSObject.Properties.Name) -and ($type -cne 'object' -or $Value.additionalProperties -isnot [bool])) { throw 'API schema additionalProperties must be boolean.' }
        if ('enum' -cin @($Value.PSObject.Properties.Name)) {
            $values = BoundedArray $Value 'enum' 64; $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            if ($values.Count -eq 0) { throw 'Empty API schema enum.' }
            foreach ($value in $values) {
                $matches = switch -CaseSensitive ($type) {
                    'string' { $value -is [string] }; 'boolean' { $value -is [bool] }; 'null' { $null -eq $value }
                    'integer' { $value -is [int] -or $value -is [long] }; 'number' { $value -is [int] -or $value -is [long] -or $value -is [double] -or $value -is [decimal] }; default { $false }
                }
                if (-not $matches -or -not $seen.Add(($value | ConvertTo-Json -Compress -Depth 2))) { throw 'Invalid API schema enum.' }
            }
        }
    }
    $api = $Manifest.api
    Fields $api @('contractVersion','description','operations')
    $contractVersion = $null
    if (-not [Version]::TryParse((Text $api 'contractVersion' 32), [ref]$contractVersion)) { throw 'API contractVersion must be an explicit numeric version (for example 1.0).' }
    $null = Text $api 'description' 4000
    $ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $routes = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($operation in (BoundedArray $api 'operations' 64)) {
        Fields $operation @('id','description','method','path','context','readOnly','parameters','requestSchema','responseSchema','permissions','largeRead','hostAdmission')
        $id = Text $operation 'id' 80
        if ($id -cnotmatch '^[a-z][a-zA-Z0-9.-]{0,79}$' -or -not $ids.Add($id)) { throw 'Invalid or duplicate API operation ID.' }
        $null = Text $operation 'description' 4000
        $method = Text $operation 'method' 8; $path = Text $operation 'path' 1024; $context = Text $operation 'context' 16
        if ($method -cnotin @('GET','POST','PUT','PATCH','DELETE','HEAD') -or -not $routes.Add($method + ' ' + $path)) { throw 'Invalid or duplicate API method/path.' }
        if (-not $path.StartsWith('/') -or $path.StartsWith('//') -or $path.Length -eq 1 -or $path -match '[\\%:?#]') { throw 'API path must be a local package route, not a URL.' }
        $placeholders = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($part in $path.Substring(1).Split('/')) {
            if ($part -cmatch '^\{([a-zA-Z][a-zA-Z0-9]{0,63})\}$') { if (-not $placeholders.Add($Matches[1])) { throw 'Duplicate API placeholder.' } }
            elseif ($part -cnotmatch '^[a-zA-Z0-9_-][a-zA-Z0-9._-]*$' -or $part -in @('.','..')) { throw 'Invalid API path segment.' }
        }
        if ($context -cnotin @('global','project','worktree') -or (($context -cne 'global') -ne $placeholders.Contains('projectId'))) { throw 'API context must match the projectId path placeholder.' }
        if ($operation.readOnly -isnot [bool]) { throw 'API readOnly must be explicit boolean.' }
        if ('largeRead' -cin @($operation.PSObject.Properties.Name) -and
            ($operation.largeRead -isnot [bool] -or !$operation.largeRead -or $method -cne 'GET' -or !$operation.readOnly -or $context -ceq 'global')) {
            throw 'largeRead:true requires a read-only project or worktree GET.'
        }
        $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal); $bound = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        if ($context -cne 'global') { $null = $bound.Add('projectId') }
        foreach ($parameter in (BoundedArray $operation 'parameters' 32)) {
            Fields $parameter @('name','location','required','schema')
            $name = Text $parameter 'name' 64; $location = Text $parameter 'location' 8
            if ($name -cnotmatch '^[a-zA-Z][a-zA-Z0-9]{0,63}$' -or -not $names.Add($name) -or $location -cnotin @('path','query') -or $parameter.required -isnot [bool]) { throw 'Invalid API parameter; only primitive path/query binding is supported.' }
            if ($location -ceq 'path' -and (-not $parameter.required -or -not $placeholders.Contains($name) -or (-not $bound.Add($name) -and $name -cne 'projectId'))) { throw 'Required API path parameter must match its placeholder.' }
            if ($location -ceq 'query' -and $placeholders.Contains($name)) { throw 'API path placeholder cannot be query-bound.' }
            Schema $parameter.schema
            if ($parameter.schema.type -cnotin @('string','integer','number','boolean')) { throw 'API parameters must have primitive schemas.' }
            if ($name -ceq 'projectId' -and ($location -cne 'path' -or $parameter.schema.type -cne 'string')) { throw 'projectId must be a host-bound string path parameter.' }
        }
        if (-not $bound.SetEquals($placeholders) -or ($context -ceq 'worktree' -and -not $names.Contains('directory'))) { throw 'Missing API path/worktree parameters.' }
        Schema $operation.responseSchema
        if ('requestSchema' -cin @($operation.PSObject.Properties.Name)) {
            $request = $operation.requestSchema
            Schema $request
            if ($method -cne 'POST' -or $operation.readOnly -or $context -ceq 'global' -or $request.type -cne 'object' -or
                'requestId' -cnotin @($request.properties.PSObject.Properties.Name) -or $request.properties.requestId.type -cne 'string' -or
                $request.properties.requestId.format -cne 'uuid' -or 'requestId' -cnotin @($request.required)) {
                throw 'Command requestSchema requires a project/worktree POST with readOnly=false and required string requestId (format uuid).'
            }
        }
        if ('hostAdmission' -cin @($operation.PSObject.Properties.Name)) {
            if ($operation.hostAdmission -cne 'application-command-v1' -or $method -cne 'POST' -or $operation.readOnly -or
                $context -cne 'project' -or 'requestSchema' -cnotin @($operation.PSObject.Properties.Name)) { throw 'hostAdmission requires application-command-v1 on a controlled project POST.' }
            foreach ($pair in @(@('directory','string'),@('expectedProfileVersion','string'),@('expectedBindingRevision','integer'))) {
                if ($pair[0] -cnotin @($operation.requestSchema.required) -or $operation.requestSchema.properties.($pair[0]).type -cne $pair[1]) { throw 'Application admission requires typed directory/profile/binding fields.' }
            }
        }
        $permissions = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($permission in (BoundedArray $operation 'permissions' 16)) {
            if ($permission -isnot [string] -or $permission.Length -gt 128 -or $permission -cnotmatch '^[a-z][a-zA-Z0-9.-]{0,79}$' -or -not $permissions.Add($permission)) { throw 'Invalid or duplicate API permission.' }
        }
    }
}

function Assert-TodoGraphPluginContributions($Manifest) {
    $claimed = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $named = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($item in $Manifest.contributions) {
        if ($item -isnot [pscustomobject]) { throw 'UI contribution must be an object.' }
        foreach ($property in $item.PSObject.Properties.Name) {
            if ($property -cnotin @('slot','entry','element','order','title','aliases','optionalInformation')) { throw "Unknown UI contribution field: $property" }
        }
        if ($item.slot -isnot [string] -or $item.slot -cnotmatch '^[a-z][a-z0-9.-]{1,79}$' -or $item.element -isnot [string] -or
            $item.element -cnotmatch '^[a-z][a-z0-9]*-[a-z0-9-]+$' -or $item.entry -isnot [string] -or -not $item.entry.EndsWith('.js', [StringComparison]::Ordinal)) { throw 'Invalid UI contribution.' }
        if ('order' -cin @($item.PSObject.Properties.Name) -and ($item.order -isnot [int] -and $item.order -isnot [long] -or $item.order -lt [int]::MinValue -or $item.order -gt [int]::MaxValue)) { throw 'UI contribution order must be an Int32 priority.' }
        if ('optionalInformation' -cin @($item.PSObject.Properties.Name) -and ($item.slot -cne 'repository.row-tags' -or $item.optionalInformation -isnot [bool])) { throw 'Use the exact optionalInformation boolean field on repository.row-tags only.' }
        if ($item.slot -cin @('worktree.tab','project.tab','worktree.panel') -and
            ($item.title -isnot [string] -or [string]::IsNullOrWhiteSpace($item.title) -or $item.title.Length -gt 80 -or $item.title -cne $item.title.Trim() -or
                $item.title -match '[\x00-\x1f\x7f-\x9f]' -or -not $named.Add($item.slot + ':' + $item.element))) { throw 'Named UI tabs/panels require a title up to 80 characters and a unique element within the slot.' }
        if ('aliases' -cin @($item.PSObject.Properties.Name)) {
            if ($item.slot -cne 'worktree.tab' -or $item.aliases -isnot [Array] -or $item.aliases.Count -gt 8) { throw 'aliases must be an array of at most 8 strings on worktree.tab only.' }
            foreach ($alias in $item.aliases) {
                if ($alias -isnot [string] -or $alias -cnotmatch '^[a-z][a-z0-9-]{0,63}$' -or $alias -cin @('work','changes') -or -not $claimed.Add($alias)) { throw 'Invalid, reserved or duplicate worktree.tab alias.' }
            }
        }
    }
}

function New-TodoGraphPluginInstallation {
    param([string]$PackagePath, [string]$InstalledDirectory, [string]$StageDirectory,
        [Nullable[Guid]]$ProjectId, [string]$ProjectName)
    if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use the protected standard updater.' }
    $source = [IO.Path]::GetFullPath($PackagePath).TrimEnd('\', '/')
    $stage = [IO.Path]::GetFullPath($StageDirectory)
    Assert-TodoGraphPlainPluginPath $InstalledDirectory
    Assert-TodoGraphPlainPluginPath $stage
    if ($stage.StartsWith($source + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Staging directory must not be inside the source package.'
    }
    $files = @(Get-TodoGraphPluginFiles $source)
    if (Test-Path -LiteralPath (Join-Path $source '.todograph-installation.json')) { throw 'Source packages cannot supply host installation metadata.' }
    if (Test-Path -LiteralPath (Join-Path $source 'disabled')) { throw 'Source packages cannot supply the host disabled marker.' }
    $before = Get-TodoGraphPluginHash $source $files
    if (Test-Path -LiteralPath $stage) { throw 'Staging directory already exists.' }
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    foreach ($file in $files) {
        $target = Join-Path $stage $file.Substring($source.Length + 1)
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        [IO.File]::Copy($file, $target, $false)
    }
    $stagedHash = Get-TodoGraphPluginHash $stage @(Get-TodoGraphPluginFiles $stage)
    if ($before -ne $stagedHash -or $before -ne (Get-TodoGraphPluginHash $source @(Get-TodoGraphPluginFiles $source))) {
        throw 'Package changed while preparing installation. Nothing was installed.'
    }
    $manifestFile = Join-Path $stage 'plugin.json'
    if (-not (Test-Path -LiteralPath $manifestFile) -or (Get-Item -LiteralPath $manifestFile).Length -gt 65536) { throw 'Missing or oversized plugin.json.' }
    $manifestJson = [IO.File]::ReadAllText($manifestFile)
    $manifest = $manifestJson | ConvertFrom-Json
    foreach ($property in $manifest.PSObject.Properties.Name) {
        if ($property -cnotin @('id', 'name', 'version', 'apiVersion', 'assembly', 'contributions', 'dependencies', 'runtimeMode', 'exports', 'api', 'launchPresentation', 'launchCommands', 'releasedAt', 'icon')) { throw "Unknown manifest field: $property" }
    }
    Assert-TodoGraphPluginPublicApi $manifestJson $manifest
    if ('icon' -cin @($manifest.PSObject.Properties.Name) -and ($manifest.icon -isnot [string] -or $manifest.icon -cnotmatch '\A[a-z][a-z0-9_]{0,63}\z')) {
        throw 'icon must be a lowercase local Material Symbols name up to 64 characters, not a URL or HTML.'
    }
    Assert-TodoGraphPluginContributions $manifest
    Assert-TodoGraphLaunchPresentation $manifest
    Assert-TodoGraphLaunchCommands $manifest
    Assert-TodoGraphReleaseMetadata $manifest
    $version = $null
    if ($manifest.id -cnotmatch '^[a-z][a-z0-9-]{1,63}$' -or [string]::IsNullOrWhiteSpace($manifest.name) -or
        $manifest.apiVersion -ne 1 -or -not [Version]::TryParse($manifest.version, [ref]$version)) { throw 'Invalid plugin manifest.' }
    $runtimeMode = if ('runtimeMode' -cin @($manifest.PSObject.Properties.Name)) { $manifest.runtimeMode } else { 'startup' }
    if ($runtimeMode -cnotin @('startup', 'isolated-v1')) {
        throw 'Unsupported runtimeMode; expected startup or isolated-v1.'
    }
    if (($runtimeMode -ceq 'isolated-v1') -and [string]::IsNullOrWhiteSpace([string]$manifest.assembly)) {
        throw 'Unsupported runtimeMode; isolated-v1 requires a backend DLL and a compatible host.'
    }
    if ('exports' -cin @($manifest.PSObject.Properties.Name)) {
        if ($manifest.exports -isnot [Array] -or @($manifest.exports | Where-Object { $_ -cnotin @('assignment-guard','application-launch-engine','application-launch-provider','development-chat-feature','worktree-mutation-guard-v1') }).Count -gt 0 -or
            @($manifest.exports | Select-Object -Unique).Count -ne @($manifest.exports).Count -or ($manifest.exports.Count -gt 0 -and $runtimeMode -cne 'isolated-v1')) {
            throw 'Unsupported exports; use unique supported capabilities on isolated-v1.'
        }
    }
    $destination = Join-Path $InstalledDirectory $manifest.id
    if (Test-Path -LiteralPath $destination) { throw "Plugin '$($manifest.id)' is already installed. This command only installs new IDs; existing data were not changed." }
    $entries = @($manifest.contributions | ForEach-Object {
        if ($_.slot -cnotmatch '^[a-z][a-z0-9.-]{1,79}$' -or $_.element -cnotmatch '^[a-z][a-z0-9]*-[a-z0-9-]+$' -or $_.entry -cnotmatch '\.js$') { throw 'Invalid UI contribution.' }
        if ($_.slot -cin @('worktree.tab','project.tab','worktree.panel') -and
            ([string]::IsNullOrWhiteSpace($_.title) -or $_.title.Length -gt 80 -or $_.title -cne $_.title.Trim() -or $_.title -match '[\x00-\x1f\x7f-\x9f]')) { throw 'Named UI tabs/panels require a title up to 80 characters.' }
        $_.entry
    })
    if ($manifest.assembly) { $entries += $manifest.assembly }
    foreach ($entry in $entries) {
        if ([string]::IsNullOrWhiteSpace($entry) -or [IO.Path]::IsPathRooted($entry) -or $entry.Contains('\') -or
            @($entry.Split('/') | Where-Object { $_ -in @('', '.', '..') -or $_.Contains(':') }).Count) { throw "Invalid package entry: $entry" }
        if (-not [IO.File]::Exists((Join-Path $stage $entry))) { throw "Missing package entry: $entry" }
    }
    if ($ProjectId -eq [Guid]::Empty) { throw 'ProjectId must not be empty.' }
    $installation = @{ projectId = $ProjectId; projectName = $(if ($ProjectId) { $ProjectName } else { $null }) }
    [IO.File]::WriteAllText((Join-Path $stage '.todograph-installation.json'), ($installation | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
    Write-Host "Prepared trusted plugin '$($manifest.id)' $($manifest.version); project=$ProjectId; SHA256=$before. Package code has not been executed."
    return [PSCustomObject]@{ Id = $manifest.id; Version = $manifest.version; ProjectId = $ProjectId; Directory = $stage; Destination = $destination;
        Sha256 = $before; InstallationHash = (Get-TodoGraphPluginHash $stage @(Get-TodoGraphPluginFiles $stage)) }
}

function Assert-TodoGraphReleaseMetadata($Manifest) {
    if ('releasedAt' -cnotin @($Manifest.PSObject.Properties.Name) -or $null -eq $Manifest.releasedAt) { return }
    $value = $Manifest.releasedAt
    $parsed = [DateTimeOffset]::MinValue
    if ($value -isnot [string] -or $value.Length -lt 20 -or $value.Length -gt 35 -or
        $value -cnotmatch '\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?(Z|\+00:00)\z' -or
        -not [DateTimeOffset]::TryParse($value, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$parsed) -or
        $parsed.Offset -ne [TimeSpan]::Zero) { throw 'releasedAt must be an ISO 8601 UTC timestamp of this version, not an installation date.' }
}

function Assert-TodoGraphLaunchPresentation($Manifest) {
    if ('launchPresentation' -cnotin @($Manifest.PSObject.Properties.Name)) { return }
    if ($Manifest.launchPresentation -isnot [Array] -or $Manifest.launchPresentation.Count -gt 32 -or
        ('application-launch-provider' -cnotin @($Manifest.exports) -and 'launchCommands' -cnotin @($Manifest.PSObject.Properties.Name))) { throw 'launchPresentation requires a launch-provider or command mode and at most32 entries.' }
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $Manifest.launchPresentation) {
        if ($entry -isnot [pscustomobject]) { throw 'Invalid launchPresentation entry.' }
        foreach ($field in $entry.PSObject.Properties.Name) {
            if ($field -cnotin @('component','infrastructure')) { throw "Unknown launchPresentation field: $field" }
        }
        if ($entry.component -isnot [string] -or $entry.component -cnotmatch '^[A-Za-z][A-Za-z0-9_-]{0,63}$' -or -not $names.Add($entry.component) -or
            ('infrastructure' -cin @($entry.PSObject.Properties.Name) -and $entry.infrastructure -isnot [bool])) { throw 'Invalid or duplicate launchPresentation component.' }
    }
}

function Assert-TodoGraphLaunchCommands($Manifest) {
    if ('launchCommands' -cnotin @($Manifest.PSObject.Properties.Name)) { return }
    function Fields($Value, [string[]]$Allowed) {
        if ($Value -isnot [pscustomobject]) { throw 'launchCommands metadata must be an object.' }
        foreach ($name in $Value.PSObject.Properties.Name) { if ($name -cnotin $Allowed) { throw "Unknown launchCommands field: $name" } }
    }
    function Text($Value, [string]$Name, [int]$Limit = 80) {
        $text = $Value.$Name
        if ($text -isnot [string] -or [string]::IsNullOrWhiteSpace($text) -or $text.Length -gt $Limit -or $text -cne $text.Trim() -or $text -match '[\x00-\x1f\x7f-\x9f]') { throw "Invalid launchCommands text: $Name" }
        return $text
    }
    $commands = $Manifest.launchCommands
    Fields $commands @('contract','apiContractVersion','resultContract','start','stop','status','observations','actions')
    foreach ($name in @('contract','apiContractVersion','resultContract','start','stop','status','observations')) { $null = Text $commands $name }
    if ($commands.contract -cne 'application-launch-commands-v1' -or $Manifest.runtimeMode -cne 'isolated-v1' -or !$Manifest.assembly -or
        'worktree-mutation-guard-v1' -cnotin @($Manifest.exports) -or @($Manifest.exports | Where-Object { $_ -cin @('application-launch-provider','application-launch-engine') }).Count -or
        !$Manifest.api -or $commands.apiContractVersion -cne $Manifest.api.contractVersion -or $Manifest.launchPresentation -isnot [Array] -or $Manifest.launchPresentation.Count -eq 0 -or
        $commands.resultContract -cnotmatch '^[a-z][a-zA-Z0-9.-]{0,79}$') { throw 'Command mode requires isolated backend, owner guard, presentation and matching API version, not managed exports.' }
    $used = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    function Operation([string]$Id, [bool]$Command, [string[]]$Parameters) {
        if ($Id -cnotmatch '^[a-z][a-zA-Z0-9.-]{0,79}$' -or !$used.Add($Id)) { throw 'Invalid or duplicate command operation reference.' }
        $found = @($Manifest.api.operations | Where-Object { $_.id -ceq $Id })
        if ($found.Count -ne 1) { throw "Undeclared command operation: $Id" }
        $op = $found[0]
        if (@($op.permissions).Count -ne 0 -or $op.readOnly -ne (!$Command)) { throw 'Invalid command operation permission/mutability.' }
        if ($Command) {
            if ($op.method -cne 'POST' -or $op.context -cne 'project' -or $op.hostAdmission -cne 'application-command-v1') { throw 'Command requires admitted project POST.' }
            foreach ($pair in @(@('requestId','string'),@('directory','string'),@('component','string'),@('expectedProfileVersion','string'),@('expectedBindingRevision','integer'))) {
                if ($pair[0] -cnotin @($op.requestSchema.required) -or $op.requestSchema.properties.($pair[0]).type -cne $pair[1]) { throw 'Command requires typed UUID/component/directory/profile/binding fields.' }
            }
            if ($op.requestSchema.properties.requestId.format -cne 'uuid') { throw 'Command requires UUID format.' }
        } else {
            if ($op.method -cne 'GET' -or $op.context -cne 'worktree') { throw 'Command status requires worktree GET.' }
            foreach ($name in $Parameters) {
                if (!@($op.parameters | Where-Object { $_.name -ceq $name -and $_.location -ceq 'query' -and $_.required -eq $true -and $_.schema.type -ceq 'string' }).Count) { throw "Missing command-read string parameter: $name" }
            }
            if (@($op.parameters | Where-Object { $_.name -cne 'projectId' -and $_.name -cnotin $Parameters }).Count) { throw 'Unsupported command-read parameter binding.' }
        }
    }
    Operation $commands.start $true @(); Operation $commands.stop $true @()
    Operation $commands.status $false @('directory','component','runId'); Operation $commands.observations $false @('directory')
    if ('actions' -cin @($commands.PSObject.Properties.Name)) {
        if ($commands.actions -isnot [Array] -or $commands.actions.Count -gt 32) { throw 'At most32 command actions.' }
        $keys = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($action in $commands.actions) {
            Fields $action @('id','component','title','description','contract','command','status')
            foreach ($name in @('id','component','title','contract','command','status')) { $null = Text $action $name }
            $null = Text $action 'description' 4000
            if ($action.id -cnotmatch '^[a-z][a-zA-Z0-9.-]{0,79}$' -or $action.contract -cnotmatch '^[a-z][a-zA-Z0-9.-]{0,79}$' -or
                $action.component -cnotin @($Manifest.launchPresentation | ForEach-Object { $_.component }) -or !$keys.Add($action.component + "`0" + $action.id)) { throw 'Invalid or duplicate command action.' }
            Operation $action.command $true @(); Operation $action.status $false @('directory','component','operationId')
        }
    }
}

function Assert-TodoGraphPreparedBackendLifecycle([string]$Directory) {
    Assert-TodoGraphPlainPluginPath $Directory
    $manifest = [IO.File]::ReadAllText((Join-Path $Directory 'plugin.json')) | ConvertFrom-Json
    if ($manifest.assembly -and $manifest.runtimeMode -cne 'isolated-v1') {
        throw 'Backend startup/root-DI installation is no longer supported. Prepare an explicitly verified isolated-v1 package; DLL/data were not replaced.'
    }
}

function Assert-TodoGraphUpdateRequiresHost([string]$PreviousDirectory, [string]$NextDirectory) {
    $previous = [IO.File]::ReadAllText((Join-Path $PreviousDirectory 'plugin.json')) | ConvertFrom-Json
    $next = [IO.File]::ReadAllText((Join-Path $NextDirectory 'plugin.json')) | ConvertFrom-Json
    Assert-TodoGraphPluginContributions $previous
    Assert-TodoGraphPluginContributions $next
    if ($previous.runtimeMode -cne 'isolated-v1' -or $next.runtimeMode -cne 'isolated-v1') { return }
    function HostContract($Manifest) {
        [ordered]@{ id=$Manifest.id; apiVersion=$Manifest.apiVersion; assembly=$Manifest.assembly;
            dependencies=@($Manifest.dependencies | Where-Object { $null -ne $_ }); exports=@($Manifest.exports | Where-Object { $null -ne $_ }); launchCommands=$Manifest.launchCommands;
            contributions=@(foreach ($item in $Manifest.contributions) { [ordered]@{ slot=$item.slot; entry=$item.entry; element=$item.element; order=[int]$item.order; title=$item.title; aliases=@($item.aliases | Where-Object { $null -ne $_ }); optionalInformation=[bool]$item.optionalInformation } }) } | ConvertTo-Json -Depth 8 -Compress
    }
    if ((HostContract $previous) -ceq (HostContract $next)) {
        throw 'Compatible isolated backend update requires update:todo-graph-plugin, not a host restart. Build/check the package separately and use explicit Info/Update/Status with its original baseline. No application stop was performed.'
    }
}

function Install-TodoGraphPreparedPlugin($Prepared) {
    if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use the protected standard updater.' }
    Assert-TodoGraphPreparedBackendLifecycle $Prepared.Directory
    Assert-TodoGraphPlainPluginPath $Prepared.Directory
    Assert-TodoGraphPlainPluginPath $Prepared.Destination
    if ($Prepared.InstallationHash -ne (Get-TodoGraphPluginHash $Prepared.Directory @(Get-TodoGraphPluginFiles $Prepared.Directory))) {
        throw 'Prepared package or ownership metadata changed. Nothing was installed.'
    }
    # Atomic publication of a new ID only: never replace another package or its data.
    [IO.Directory]::Move($Prepared.Directory, $Prepared.Destination)
    Write-Host "Installed trusted package '$($Prepared.Id)'. It will be loaded by the next standard application start."
}
