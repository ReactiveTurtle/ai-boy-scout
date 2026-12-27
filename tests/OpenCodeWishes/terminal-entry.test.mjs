import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdtemp, mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import test from 'node:test';

const exec = promisify(execFile), helper = resolve('tests/OpenCodeWishes/terminal.ps1');
async function fixture() {
  assert(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use invoke-verify.ps1');
  await mkdir('artifacts', { recursive: true });
  const root = await mkdtemp(resolve('artifacts/terminal-entry-')), state = join(root, 'absent.json');
  // Inert, absent process identity; neither check attaches a console, launches a
  // client, activates a window or touches a production session/queue record.
  await writeFile(state, JSON.stringify({ pid: 2147483647, started: '2020-01-01T00:00:00.0000000Z', exe: 'C:/absent/opencode.exe', session: 'own-entry-fixture' }));
  return state;
}
test('isolated -File entry accepts the read-only process probe', async () => {
  const state = await fixture();
  const result = await exec('pwsh', ['-NoProfile', '-File', helper, '-Action', 'Process', '-StatePath', state], { windowsHide: true, timeout: 15000 });
  assert.equal(JSON.parse(result.stdout).state, 'Absent');
});
test('in-process invocation is rejected before console attachment', async () => {
  const state = await fixture();
  await assert.rejects(exec('pwsh', ['-NoProfile', '-Command', `& '${helper.replaceAll("'", "''")}' -Action Process -StatePath '${state.replaceAll("'", "''")}'`],
    { windowsHide: true, timeout: 15000 }), error => {
    assert.equal(error.code, 1);
    assert.match(error.stderr, /separate pwsh -NoProfile -File process/);
    return true;
  });
});
test('script-scope foreach variables cannot overwrite constrained terminal parameters', async () => {
  const command = String.raw`
  $tokens=$null;$errors=$null
  $ast=[Management.Automation.Language.Parser]::ParseFile($env:OWN_TERMINAL_HELPER,[ref]$tokens,[ref]$errors)
  if($errors.Count){throw ($errors|Out-String)}
  $names=@($ast.ParamBlock.Parameters|ForEach-Object {$_.Name.VariablePath.UserPath})
  foreach($loop in $ast.FindAll({param($n)$n -is [Management.Automation.Language.ForEachStatementAst]},$true)){
    $nested=$false
    for($p=$loop.Parent;$p;$p=$p.Parent){
      if($p -is [Management.Automation.Language.FunctionDefinitionAst] -or $p -is [Management.Automation.Language.ScriptBlockExpressionAst]){$nested=$true;break}
    }
    if(!$nested -and $names -contains $loop.Variable.VariablePath.UserPath){throw "Parameter shadowed by loop: $($loop.Variable.VariablePath.UserPath)"}
  }
  'PARAMETER-SCOPE-PASS'
  `;
  const result = await exec('pwsh', ['-NoProfile', '-Command', command], {
    windowsHide: true, timeout: 15000, env: { ...process.env, OWN_TERMINAL_HELPER: helper },
  });
  assert.match(result.stdout, /PARAMETER-SCOPE-PASS/);
});
