// Real CreateNew/flush receipts on OWN temp paths; FAKE desktop/process/Win32
// adapters. Never imports/executes terminal.ps1 or calls an actual activation API.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdtemp, mkdir, rm, readFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { tmpdir } from 'node:os';

const exec = promisify(execFile);
const common = String.raw`
$ErrorActionPreference='Stop'
. $env:FOCUS_HELPER_TEST_PATH
$state=Join-Path $env:FOCUS_OWN_TEMP 'client.json'
$e=@{pid=4242;started='2026-12-21T07:00:00.0000000Z';exe='C:\own-fixture\opencode.exe';launchId='own-original-launch';session='ses_own'}
function Good([long]$Foreground=200) {
  @{lockState='Unlocked';pid=$e.pid;started=$e.started;exe=$e.exe;launchId=$e.launchId;session=$e.session;
    hwnd=100;windowPid=$e.pid;root=100;rootOwner=100;rootPid=$e.pid;rootOwnerPid=$e.pid;
    visible=$true;maximized=$true;iconic=$false;foreground=$Foreground}
}
$script:q=@((Good),(Good),(Good 100));$script:reads=0;$script:activations=0
$read={ $index=[Math]::Min($script:reads,$script:q.Count-1);$script:reads++;return $script:q[$index] }
$activate={param($handle) if($handle -ne 100){throw 'Wrong target'};$script:activations++;return $true}
$run={ Invoke-OwnedFocus -Strict -StatePath $state -Expected $e -ReadSnapshot $read -Activate $activate }
function Check([bool]$Value,[string]$Label){if(!$Value){throw "Assertion: $Label"}}
function MustFail([scriptblock]$Code,[string]$Pattern){
  try { & $Code | Out-Null } catch { if($_.Exception.Message -notmatch $Pattern){throw};return }
  throw "Expected failure matching $Pattern"
}
`;
async function fake(t, body) {
  const parent = join(tmpdir(), 'opencode'); await mkdir(parent, { recursive: true });
  const path = await mkdtemp(join(parent, 'wish29-focus-owned-'));
  t.after(() => rm(path, { recursive: true, force: true }));
  const result = await exec('pwsh', ['-NoProfile', '-Command', `${common}\n${body}\n'FAKE-ADAPTER-PASS'`], {
    timeout: 20000, maxBuffer: 1024 * 1024, windowsHide: true,
    env: { ...process.env, FOCUS_OWN_TEMP: path, FOCUS_HELPER_TEST_PATH: resolve('tests/OpenCodeWishes/focus-owned.ps1') },
  });
  assert.match(result.stdout, /FAKE-ADAPTER-PASS/);
}

test('one fake activation: flushed original intent exists BEFORE API; readback and repeat denial', async t => fake(t, String.raw`
$activate={param($handle)
  $script:activations++
  $intent=Get-Content "$state.focus-attempt.json" -Raw|ConvertFrom-Json
  Check ($intent.state -ceq 'Attempting' -and $intent.outcome -ceq 'Unknown') 'persistent intent before API'
  Check ($intent.identity.launchId -ceq $e.launchId -and $intent.window -eq $handle) 'exact original target'
  return $true
}
$result=& $run
Check ($result.state -ceq 'FocusedExactClient' -and $script:activations -eq 1 -and $script:reads -eq 3) 'one API plus fresh readback'
$hash=(Get-FileHash "$state.focus-attempt.json").Hash
MustFail $run 'consumed'
Check ($script:activations -eq 1 -and $script:reads -eq 3) 'no second API or observation'
Check ((Get-FileHash "$state.focus-attempt.json").Hash -ceq $hash) 'original intent immutable'
`));

test('already foreground consumes attempt with zero activation; later loss cannot rearm it', async t => fake(t, String.raw`
$script:q=@((Good 100),(Good 100),(Good 100))
$result=& $run
Check ($result.state -ceq 'AlreadyForeground' -and $script:activations -eq 0) 'no unnecessary activation'
$script:q=@((Good));$script:reads=0
MustFail $run 'consumed'
Check ($script:activations -eq 0) 'no later activation'
`));

test('ownership, stale/reused process, root/rootowner, desktop and malformed window observations deny before API', async t => fake(t, String.raw`
$changes=@(
  @{pid=999},@{started='reused'},@{exe='foreign.exe'},@{launchId='foreign'},@{session='ses_foreign'},
  @{hwnd=0},@{windowPid=999},@{root=200},@{rootOwner=200},@{rootPid=999},@{rootOwnerPid=999},
  @{visible=$false},@{maximized=$false},@{iconic=$true},@{visible=$null},@{maximized='true'},
  @{lockState='Locked'},@{lockState=$null},@{lockState='Unknown'},@{foreground=0},@{foreground=$null}
)
$n=0
foreach($change in $changes){
  $state=Join-Path $env:FOCUS_OWN_TEMP "invalid-$n.json";$n++
  $sample=Good;foreach($key in $change.Keys){$sample[$key]=$change[$key]}
  $script:q=@($sample);$script:reads=0
  MustFail $run 'FocusOwned:'
  Check ($script:activations -eq 0 -and !(Test-Path "$state.focus-attempt.json")) 'invalid target untouched'
}
`));

test('missing strict mode, identity or read capability errors never activate', async t => fake(t, String.raw`
MustFail {Invoke-OwnedFocus -StatePath $state -Expected $e -ReadSnapshot $read -Activate $activate} 'requires Strict'
MustFail {Invoke-OwnedFocus -Strict -StatePath $state -Expected $e -ReadSnapshot $read} 'incomplete'
MustFail {Invoke-OwnedFocus -Strict -StatePath $state -ReadSnapshot $read -Activate $activate} 'incomplete'
$denied={throw 'Access denied reading exact process/desktop capability'}
MustFail {Invoke-OwnedFocus -Strict -StatePath $state -Expected $e -ReadSnapshot $denied -Activate $activate} 'Access denied'
Check ($script:activations -eq 0 -and !(Test-Path "$state.focus-attempt.json")) 'no effect'
`));

test('identity change after intent denies API and keeps consumed receipt', async t => fake(t, String.raw`
$bad=Good;$bad.started='reused';$script:q=@((Good),$bad)
MustFail $run 'identity differs'
Check ($script:activations -eq 0 -and (Test-Path "$state.focus-attempt.json")) 'consumed with no activation'
MustFail $run 'consumed'
`));

test('OS false stops, persists refusal and never retries the same launch', async t => fake(t, String.raw`
$activate={param($handle)$script:activations++;return $false}
MustFail $run 'OS refused'
$result=Get-Content "$state.focus-result.json" -Raw|ConvertFrom-Json
Check ($result.state -ceq 'Stopped' -and $result.activationCalled -and $result.noRetry) 'refusal evidence'
MustFail $run 'consumed'
Check ($script:activations -eq 1) 'OS refusal not retried'
`));

test('unknown activation response consumes original attempt without retry', async t => fake(t, String.raw`
$activate={param($handle)$script:activations++;throw 'Activation response unknown'}
MustFail $run 'response unknown'
MustFail $run 'consumed'
Check ($script:activations -eq 1) 'unknown no replay'
$result=Get-Content "$state.focus-result.json" -Raw|ConvertFrom-Json
Check ($result.outcome -ceq 'NotInferred' -and $result.noRetry) 'not invented success'
`));

test('post-API focus loss or ownership change fail despite API true', async t => fake(t, String.raw`
foreach($kind in @('focus','identity','window')){
  $state=Join-Path $env:FOCUS_OWN_TEMP "$kind.json";$script:reads=0;$script:activations=0
  $after=Good 100
  if($kind -eq 'focus'){$after.foreground=200}
  if($kind -eq 'identity'){$after.exe='foreign.exe'}
  if($kind -eq 'window'){$after.hwnd=300;$after.root=300;$after.rootOwner=300}
  $script:q=@((Good),(Good),$after)
  MustFail $run 'FocusOwned:'
  MustFail $run 'consumed'
  Check ($script:activations -eq 1) 'API true still requires exact fresh focus/ownership'
}
`));

test('loss after initially already-foreground observation stops without activation', async t => fake(t, String.raw`
$script:q=@((Good 100),(Good))
MustFail $run 'focus lost after already'
MustFail $run 'consumed'
Check ($script:activations -eq 0) 'no reactivation of initially focused window'
`));

test('strict later Capture/Mouse fallback never activates; non-strict legacy still may focus once', async t => fake(t, String.raw`
foreach($action in @('Capture','Mouse')){
  Invoke-OwnedForegroundFallback -Strict -Window 100 -ReadForeground {100} -Activate $activate
  MustFail {Invoke-OwnedForegroundFallback -Strict -Window 100 -ReadForeground {200} -Activate $activate} 'later focus loss'
}
Check ($script:activations -eq 0) 'strict later loss never activates'
$script:foreground=200
Invoke-OwnedForegroundFallback -Window 100 -ReadForeground {$script:foreground} -Activate {param($w)$script:activations++;$script:foreground=$w}
Check ($script:activations -eq 1 -and $script:foreground -eq 100) 'legacy behavior retained'
`));

test('static wiring: one runner focus after readiness/coordination; strict fallback and equality retained', async () => {
  const terminal = await readFile('tests/OpenCodeWishes/terminal.ps1', 'utf8');
  const runner = await readFile('tests/OpenCodeWishes/operations-tui.mjs', 'utf8');
  assert.match(terminal, /FocusOwned requires strict mode and explicit original launchId\/PID\/start\/exe/);
  assert.match(terminal, /GetForegroundWindow\(\) -ne \$window\) \{ throw 'Strict guard: owned console lost foreground/);
  assert.equal(terminal.match(/Invoke-OwnedForegroundFallback -Strict:\$StrictInteractiveGuard/g)?.length, 2);
  assert.equal(terminal.match(/Invoke-OwnedFocus -Strict:\$StrictInteractiveGuard/g)?.length, 1);
  assert.match(terminal, /'Capture','FocusOwned'\)/); // Existing WTS gate covers FocusOwned too.
  assert.equal(runner.match(/await terminal\('FocusOwned'/g)?.length, 1);
  const focus = runner.indexOf("await terminal('FocusOwned'");
  assert(focus > runner.indexOf("'candidate-native-queue'"));
  assert(focus > runner.indexOf("assert.match(focus23[0].StateReason"));
  assert(focus < runner.indexOf("await action('open')"));
  assert.doesNotMatch(terminal, /AttachThreadInput|AllowSetForegroundWindow|SendInput|EnumWindows/);
});
