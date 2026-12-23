// Run the Git-recorded 0.3.6 owner's exact fixtures against this package. The
// generated copies live only under artifacts; no foreign worktree is edited.
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import assert from 'node:assert/strict';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const exec = promisify(execFile), proof = resolve(process.argv[2]);
await mkdir(proof);
const source = pathToFileURL(resolve('opencode/plugins/wishes/src') + '/').href;
const files = [];
for (const name of ['operation-controller.test.mjs', 'operation-owner.test.mjs']) {
  let text = (await exec('git', ['show', `ac3c8f9:opencode/plugins/wishes/test/${name}`], { encoding: 'utf8' })).stdout;
  text = text.replaceAll("'../src/owner.mjs'", JSON.stringify(source + 'owner.mjs'))
    .replaceAll("'../src/tui-controller.mjs'", JSON.stringify(source + 'tui-controller.mjs'))
    .replaceAll("new URL('../src/", `new URL('${source}`);
  if (name.startsWith('operation-controller')) {
    // The old fixture assumes task42 is first,43 second. Selection must now use
    // identity, not its former registration position; assertions stay unchanged.
    text = text.replaceAll('c.choose(1)', 'c.choose(c.rows().findIndex(task => task.id === 43))')
      .replaceAll('c.choose(0)', 'c.choose(c.rows().findIndex(task => task.id === 42))')
      .replace('f.controller.select(f.scope); await tick(); return f;', 'f.controller.select(f.scope); await tick(); f.controller.choose(f.controller.rows().findIndex(task => task.id === 42)); return f;')
      .replaceAll('c.select(f.scope); await tick();', 'c.select(f.scope); await tick(); c.choose(c.rows().findIndex(task => task.id === 42));');
  }
  const file = join(proof, name); await writeFile(file, text); files.push(file);
}
const result = await exec(process.execPath, ['--test', '--test-timeout=20000', ...files], { timeout: 90000, encoding: 'utf8', maxBuffer: 2 * 1024 * 1024 });
await writeFile(join(proof, 'output.txt'), result.stdout + result.stderr);
assert(!result.stderr.includes('not ok'));
console.log(result.stdout);
