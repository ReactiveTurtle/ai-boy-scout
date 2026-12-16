#requires -Version 7.5
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run through scripts/invoke-verify.ps1.' }

function GitAt([string]$Directory) {
    $result = & git -C $Directory @args
    if ($LASTEXITCODE) { throw "Git failed: $args" }
    $result
}
function WriteFixture([string]$Root, [string]$Path, [string]$Content) {
    $target = Join-Path $Root $Path
    [void][IO.Directory]::CreateDirectory((Split-Path $target))
    [IO.File]::WriteAllText($target, $Content)
}

$repository = Split-Path $PSScriptRoot
$temp = Join-Path $env:LOCALAPPDATA ('Temp/opencode/plugin-git-completion-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
# Keep the bounded fixture for inspection; no real remotes, installed packages or user worktrees touched.
foreach ($case in @(
    @{ Name = 'bundled'; Path = 'src/Plugins/Example' },
    @{ Name = 'project'; Path = '.todograph/plugins/example' }
)) {
    $owner = Join-Path $temp $case.Name
    $worktree = Join-Path $temp ($case.Name + '-worktree')
    [void][IO.Directory]::CreateDirectory($owner)
    GitAt $owner init --initial-branch=main | Out-Null
    GitAt $owner config user.name 'Plugin completion fixture'
    GitAt $owner config user.email 'fixture@example.invalid'
    GitAt $owner config core.hooksPath (Join-Path $temp 'no-hooks')
    Copy-Item (Join-Path $repository '.gitignore') (Join-Path $owner '.gitignore')
    $source = $case.Path + '/Plugin.cs'
    $manifest = $case.Path + '/plugin.json'
    $test = 'tests/ExampleSmoke/Program.cs'
    WriteFixture $owner 'host.txt' 'unchanged host'
    WriteFixture $owner 'unrelated.txt' 'original'
    WriteFixture $owner $source '// version 1.0.0'
    WriteFixture $owner $manifest '{"id":"example","version":"1.0.0"}'
    GitAt $owner add -- .gitignore host.txt unrelated.txt $source $manifest
    GitAt $owner commit -m 'Fixture baseline' | Out-Null
    $baseline = GitAt $owner rev-parse HEAD
    GitAt $owner -c branch.autoSetupMerge=false worktree add --no-track -b plugin-task $worktree main | Out-Null
    WriteFixture $worktree $source '// verified version 1.0.1'
    WriteFixture $worktree $manifest '{"id":"example","version":"1.0.1"}'
    WriteFixture $worktree $test '// regression for example 1.0.1'
    WriteFixture $worktree ($case.Path + '/bin/Release/Example.dll') 'not source'
    WriteFixture $worktree 'unrelated.txt' 'not part of this task'
    GitAt $worktree add -- $source $manifest $test
    GitAt $worktree commit -m 'example 1.0.1: verified plugin-only change' | Out-Null
    $sha = GitAt $worktree rev-parse HEAD
    $paths = @(GitAt $worktree diff-tree --no-commit-id --name-only -r HEAD)
    if (@($paths).Count -ne 3) { throw "Unexpected commit contents: $paths" }
    foreach ($path in @($source, $manifest, $test)) {
        if ($path -cnotin $paths) { throw "Missing committed task file: $path" }
    }
    if ((GitAt $worktree status --porcelain) -notmatch 'unrelated.txt') { throw 'Unrelated work was not preserved.' }
    # Save the unrelated fixture change separately, as another owner would; never discard it.
    GitAt $worktree add -- unrelated.txt
    GitAt $worktree commit -m 'Separate unrelated fixture work' | Out-Null
    GitAt $owner merge --ff-only plugin-task | Out-Null
    GitAt $owner merge-base --is-ancestor $sha main
    if (GitAt $owner for-each-ref '--format=%(upstream)' refs/heads/plugin-task) { throw 'Unexpected tracking.' }
    GitAt $owner worktree remove $worktree
    GitAt $owner branch --delete plugin-task | Out-Null
    foreach ($path in @($source, $manifest, $test)) {
        $committed = GitAt $owner show "${sha}:$path"
        $retained = GitAt $owner show "main:$path"
        if ($committed -cne $retained) { throw "Lost source after worktree cleanup: $path" }
    }
    if ((GitAt $owner show "main:$manifest" | ConvertFrom-Json).version -ne '1.0.1') { throw 'Lost manifest version.' }
    if (GitAt $owner diff $baseline main -- host.txt) { throw 'Host changed in plugin-only scenario.' }
    if (GitAt $owner status --porcelain) { throw 'Owner checkout is not clean.' }
    Write-Output "PASS: $($case.Name) example 1.0.1 $sha retained in owner main after worktree removal; no push."
}
Write-Output "Fixture repositories: $temp"
