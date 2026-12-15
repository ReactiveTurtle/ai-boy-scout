import assert from 'node:assert/strict';
import { access, mkdir, readdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. This prepares, never installs, an explicitly requested isolated repair package.');
const output = resolve(process.argv[2] ?? 'artifacts/worktree-size/prepared-isolated-r1');
const version = process.argv[3] ?? '2.0.7.1';
assert(/^2\.0\.7\.[1-9][0-9]*$/.test(version), 'Use a distinct numeric repair version of the approved 2.0.7 UI line.');
try { await access(output); throw new Error('Choose a NEW absent output.'); } catch (error) { if (error.code !== 'ENOENT') throw error; }
const original = resolve('artifacts/worktree-size/prepared-r1/git-worktrees');
const baseline = JSON.parse(await readFile(join(original, 'plugin.json'), 'utf8'));
assert.equal(baseline.version, '2.0.7'); assert.equal(baseline.id, 'git-worktrees');
execFileSync('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', 'scripts/publish-plugins.ps1', '-PluginId', 'git-worktrees', '-Output', output], { stdio: 'inherit' });
const target = join(output, 'git-worktrees'), manifest = JSON.parse(await readFile(join(target, 'plugin.json'), 'utf8'));
assert.equal(manifest.id, baseline.id); assert.equal(manifest.runtimeMode, baseline.runtimeMode); assert.equal(manifest.assembly, baseline.assembly);
assert.deepEqual(manifest.contributions, baseline.contributions, 'An isolated UI repair must preserve the installed contributions.');
assert.deepEqual(manifest.dependencies ?? [], baseline.dependencies ?? []); assert.deepEqual(manifest.exports ?? [], baseline.exports ?? []);
// Four-part versions are explicitly supported by the host's Version.TryParse contract;
// this repair stays above 2.0.7 but below the separately developed 2.0.8 layout.
manifest.version = version;
const stage = join(output, 'release-source'), web = join(stage, 'Web'); await mkdir(web, { recursive: true });
// After the first approved repair, freeze its complete UI source as well as the
// row/CSS overlay. Concurrent new UI dependencies/features must not enter this line.
const frozenWeb = resolve('artifacts/worktree-size/prepared-isolated-r1/release-source/Web');
await access(frozenWeb);
const copied = {};
for (const name of await readdir(frozenWeb)) {
  if (!/\.(mjs|scss)$/.test(name)) throw new Error('Unexpected UI source entry: ' + name);
  const text = await readFile(join(frozenWeb, name), 'utf8');
  copied[name] = createHash('sha256').update(text).digest('hex');
  await writeFile(join(web, name), text.replaceAll('../../UI/', 'todograph:ui/').replaceAll("../../../TodoGraph.WebApp/src/app/tokens", 'todograph:tokens')
    .replace('Без .git и перехода по ссылкам; не физический объём на диске.', 'Без .git, вложенных зарегистрированных worktree и перехода по ссылкам; не физический объём на диске.'));
}
const path = join(web, 'catalog.mjs'), source = await readFile(path, 'utf8');
const start = source.indexOf('  renderRow(t){'), end = source.indexOf('\n  render(){', start);
assert(start >= 0 && end > start && source.indexOf('  renderRow(t){', start + 1) < 0, 'Catalog shape changed: do not guess the release overlay boundary.');
const row = await readFile('tests/WorktreeSizeSmoke/ui207-row.fragment.txt', 'utf8');
await writeFile(path, source.slice(0, start) + row.trimEnd() + source.slice(end));
const styles = await readFile('tests/WorktreeSizeSmoke/ui207-catalog.scss', 'utf8');
await writeFile(join(web, 'catalog.scss'), styles);
await writeFile(join(stage, 'plugin.json'), JSON.stringify(manifest, null, 2));
execFileSync(process.execPath, ['scripts/build-plugin-ui.mjs', output, '--package', stage], { stdio: 'inherit' });
const bundle = await readFile(join(target, 'ui/main.js'), 'utf8');
for (const excluded of ['row-information', 'menu-action'])
  assert(!bundle.includes(excluded), 'Unapproved new layout leaked into isolated release: ' + excluded);
assert(bundle.includes('commit-copy') && bundle.includes('tree-title') && bundle.includes('activeSizePath') && bundle.includes('в очереди'));
await writeFile(join(target, 'plugin.json'), JSON.stringify(manifest, null, 2));
await writeFile(join(output, 'release-preparation.json'), JSON.stringify({ version: manifest.version, baseline: original, frozenWeb,
  purpose: 'Explicitly approved queue fix with previous 2.0.7 layout; shared new layout source is untouched.',
  copiedUiSourceSha256: copied, rowSha256: createHash('sha256').update(row).digest('hex'), styleSha256: createHash('sha256').update(styles).digest('hex'),
  uiSha256: createHash('sha256').update(bundle).digest('hex') }, null, 2));
console.log('Prepared isolated git-worktrees ' + version + ' (NOT installed): ' + target);
