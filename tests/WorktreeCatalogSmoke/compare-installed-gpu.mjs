import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.env.COMPACT_OUTPUT ?? `artifacts/worktree-compact/gpu-comparison-${Date.now()}`);
await mkdir(output, { recursive: true });
const results = [];
// Two explicitly approved diagnostic runs, never fallback for a failing UI test.
for (const mode of ['default', 'disable-gpu']) {
  const folder = join(output, mode);
  const exitCode = await new Promise((done, reject) => {
    const args = ['tests/WorktreeCatalogSmoke/installed-frame-profile.mjs'];
    if (mode === 'disable-gpu') args.push('--disable-gpu');
    const child = spawn(process.execPath, args, { stdio: 'inherit', env: { ...process.env, COMPACT_OUTPUT: folder, COMPACT_COMPOSITOR_TRACE: '' } });
    child.once('error', reject); child.once('exit', (code, signal) => done(code ?? signal));
  });
  assert.equal(exitCode, 0, `Diagnostic process ${mode} failed before its result could be compared.`);
  const result = JSON.parse(await readFile(join(folder, 'result.json'), 'utf8'));
  const versions = [...new Set(result.assets.filter(a => a.path.includes('/git-worktrees/')).map(a => a.version))];
  results.push({ mode, failure: result.failure ?? null, versions, browser: result.browser?.product, gpu: result.gpu, beforeFrames: result.beforeFrames, afterFrames: result.afterFrames, screenshot: result.screenshot === true, screenshotError: result.screenshotError ?? null, errors: result.errors, blockedWrites: result.blockedWrites });
  await writeFile(join(output, 'comparison.json'), JSON.stringify({ results, interpretation: 'Diagnostic comparison only; no UI regression PASS or deployment authorization is inferred.' }, null, 2));
  assert.deepEqual(versions, ['2.0.5'], 'Compare only the unchanged installed baseline, without candidate assets.');
  assert.equal(result.blockedWrites.length, 0, 'An unexpected command was blocked; stop and inspect before continuing.');
  assert.equal(result.failure, undefined, 'Incomplete diagnostic bootstrap; do not silently retry or label the graphics comparison conclusive.');
}
console.log(JSON.stringify({ output, results }, null, 2));
