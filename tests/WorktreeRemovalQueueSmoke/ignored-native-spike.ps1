$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$root = Join-Path (Get-Location) ('artifacts/worktree-ignored-native/' + [Guid]::NewGuid().ToString('N'))
$repository = Join-Path $root 'repository'
$tree = Join-Path $root 'worktree'
[IO.Directory]::CreateDirectory($repository) | Out-Null
function Git([string]$At, [string[]]$Arguments) {
    $value = & git.exe --no-optional-locks -c core.longpaths=true -C $At @Arguments
    if ($LASTEXITCODE -ne 0) { throw ('Git failed: ' + ($Arguments -join ' ')) }
    return $value
}
$null = Git $repository @('init', '--initial-branch=main')
$null = Git $repository @('config', 'user.name', 'Ignored native fixture')
$null = Git $repository @('config', 'user.email', 'fixture@example.invalid')
[IO.File]::WriteAllText((Join-Path $repository 'tracked.txt'), 'tracked')
$null = Git $repository @('add', '.')
$null = Git $repository @('commit', '-m', 'baseline')
$head = Git $repository @('rev-parse', 'HEAD')
$null = Git $repository @('-c', 'branch.autoSetupMerge=false', 'worktree', 'add', '--no-track', '-b', 'feature/ignored-fixture', $tree, 'main')
[IO.File]::WriteAllText((Join-Path $repository '.git/info/exclude'), "ignored.txt`n")
[IO.File]::WriteAllText((Join-Path $tree 'ignored.txt'), 'disposable test content')
$ignored = Git $tree @('ls-files', '--others', '--ignored', '--exclude-standard')
if ($ignored -ne 'ignored.txt') { throw 'Ignored fixture was not observed.' }
$null = Git $repository @('worktree', 'remove', '--', $tree)
if (Test-Path -LiteralPath $tree) { throw 'Native Git did not remove ignored fixture.' }
if ((Git $repository @('rev-parse', 'refs/heads/feature/ignored-fixture')) -ne $head) { throw 'Branch not preserved.' }
"PASS native git worktree remove includes ignored without --force; branch preserved. $root"
