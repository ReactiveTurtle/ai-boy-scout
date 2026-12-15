import assert from 'node:assert/strict';
import { mkdir, writeFile, readFile, cp } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { spawnSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve('artifacts/plugin-workshop/ui-sdk-' + randomUUID());
const source = join(output, 'source'); await mkdir(join(source, 'ui'), { recursive: true });
await writeFile(join(source, 'plugin.json'), JSON.stringify({ contributions: [{ entry: 'ui/main.js' }] }));
const results = [];
async function compile(name, text, succeeds) {
  await writeFile(join(source, 'ui/main.js'), text);
  const run = spawnSync(process.execPath, ['scripts/verify-workshop-ui.mjs', source, join(output, name), source], { encoding: 'utf8', timeout: 60000 });
  const diagnostics = (run.stdout ?? '') + (run.stderr ?? '');
  await writeFile(join(output, name + '.log'), diagnostics);
  assert.equal(run.status === 0, succeeds, name + ': ' + diagnostics);
  if (!succeeds) assert.match(diagnostics, /boundary|outside snapshot|not supported|traversal/i);
  results.push({ name, denied: !succeeds });
}
await compile('standard-picker', "import 'todograph:ui/ai-profile.mjs';", true);
const bundle = await readFile(join(output, 'standard-picker/ui/main.js'), 'utf8');
assert(bundle.includes('tg-ai-profile') && bundle.includes('todograph-ai-profiles-v1'), 'Real shared picker/controller, not a copied stub');
await compile('dynamic-contributions', "import {ContributionSlotController, compareContributions, contributionContext} from 'todograph:ui/contributions.mjs'; import {RemarkSourceConnection, remarkSourceProjection} from 'todograph:ui/remark-source.mjs'; globalThis.workshopSdkContractFixture = {ContributionSlotController, compareContributions, contributionContext, RemarkSourceConnection, remarkSourceProjection};", true);
const dynamicBundle = await readFile(join(output, 'dynamic-contributions/ui/main.js'), 'utf8');
assert(dynamicBundle.includes('contributionSlots') && dynamicBundle.includes('pluginremarkschange'), 'Actual generic discovery and public source protocol are bundled, not a replacement adapter');
assert(dynamicBundle.includes('requiredContextFields') && dynamicBundle.includes('contributionContext'), 'Actual project/file-scope SDK is bundled through the supported author import');
await compile('contribution-navigation', "import {navigateContribution} from 'todograph:ui/navigation.mjs'; globalThis.workshopNavigationSdkFixture = navigateContribution;", true);
const navigationBundle = await readFile(join(output, 'contribution-navigation/ui/main.js'), 'utf8');
assert(navigationBundle.includes('pluginnavigate') && navigationBundle.includes('worktree.tab') && navigationBundle.includes('cancelable: true'), 'Actual bounded navigation SDK is bundled, not a raw-URL or recipient-specific replacement');
await compile('unapproved-host-file', `import ${JSON.stringify(resolve('src/ui/task-diff-syntax.ts').replaceAll('\\', '/'))};`, false);
await compile('sdk-traversal', "import 'todograph:ui/../../ui/ai-profile-controller.ts';", false);
await compile('external-import', "import 'https://example.invalid/picker.js';", false);
// Compile an immutable copy of the actual affected UI, without backend execution,
// Git operations, hooks or any write to the source package.
const actual = join(output, 'safe-rebase-source');
await mkdir(actual);
for (const name of ['plugin.json', 'Web', 'ui']) {
  try { await cp(resolve('src/Plugins/Optional/safe-rebase', name), join(actual, name), { recursive: true, errorOnExist: true }); }
  catch (error) { if (error.code !== 'ENOENT') throw error; }
}
const run = spawnSync(process.execPath, ['scripts/verify-workshop-ui.mjs', actual, join(output, 'safe-rebase-ui'), resolve('src/Plugins/Optional/safe-rebase')], { encoding: 'utf8', timeout: 60000 });
await writeFile(join(output, 'safe-rebase.log'), (run.stdout ?? '') + (run.stderr ?? ''));
assert.equal(run.status, 0, run.stderr);
await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, results, actualUiCompiled: true, backendExecuted: false, rebaseExecuted: false }, null, 2));
console.log('PASS standard AI-picker, generic dynamic contributions/source protocol and actual safe-rebase UI compile; unrelated host/traversal/URL imports denied. ' + output);
