import assert from 'node:assert/strict';
import { mkdir, readdir, readFile, writeFile, copyFile } from 'node:fs/promises';
import { resolve, join, dirname } from 'node:path';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Preparation is not installation.');
const output = resolve(process.argv[2]);
const baseline = resolve(process.argv[3] ?? 'artifacts/worktree-size/prepared-isolated-r3');
const original = join(baseline, 'git-worktrees'), originalSource = join(baseline, 'release-source');
const version = process.argv[4] ?? '2.0.7.3';
const pinsSource = resolve('artifacts/pinned-lists-c15e82/prepared-r2/release-source');
await mkdir(dirname(output), { recursive: true }); await mkdir(output, { recursive: false });
const target = join(output, 'git-worktrees'), source = join(output, 'release-source');
let copied = 0;
async function copy(from, to) {
  await mkdir(to);
  for (const entry of await readdir(from, { withFileTypes: true })) {
    assert(!entry.isSymbolicLink() && ++copied < 4096, 'Unexpected source link or unbounded package');
    if (entry.isDirectory()) await copy(join(from, entry.name), join(to, entry.name)); else { assert(entry.isFile()); await copyFile(join(from, entry.name), join(to, entry.name)); }
  }
}
await copy(original, target); await copy(originalSource, source);
const manifest = JSON.parse(await readFile(join(original, 'plugin.json'), 'utf8')); assert.equal(manifest.id, 'git-worktrees'); assert.equal(manifest.version, '2.0.7.2'); assert.equal(manifest.runtimeMode, 'isolated-v1');
assert.equal(version, '2.0.7.3'); const previousVersion = manifest.version; manifest.version = version;
await writeFile(join(source, 'plugin.json'), JSON.stringify(manifest, null, 2)); await mkdir(join(source, 'Shared'));
await copyFile(join(pinsSource, 'Shared/pinned-items.ts'), join(source, 'Shared/pinned-items.ts'));
const current = await readFile(join(pinsSource, 'Web/catalog.mjs'), 'utf8');
let catalog = await readFile(join(source, 'Web/catalog.mjs'), 'utf8');
function replace(old, next) { assert(catalog.includes(old) && catalog.indexOf(old) === catalog.lastIndexOf(old), 'Release boundary changed; do not guess: ' + old); catalog = catalog.replace(old, next); }
replace('rows, selection, samePath, stateChoices', 'rows, selection, samePath, pathKey, stateChoices');
replace("import styles from './catalog.scss';", "import { PinnedItems } from '../Shared/pinned-items.ts';\nimport styles from './catalog.scss';");
replace('expandedRows:{state:true} };', 'expandedRows:{state:true},pinState:{state:true},pinMessage:{state:true} };');
replace('connectedCallback(){super.connectedCallback();', 'connectedCallback(){super.connectedCallback();this.pins?.connect();this.pins?.refresh();');
replace('if(!this.isConnected){clearInterval', 'if(!this.isConnected){this.pins?.dispose();clearInterval');
replace('this.loaded=false;this.restore();void this.load();', 'this.loaded=false;this.preparePins();this.restore();this.watchPins();void this.load();');
replace('this.fromCache=false;this.loaded=true;try', 'this.fromCache=false;this.loaded=true;this.watchPins();try');
const methods = ['preparePins', 'watchPins', 'async togglePin'].map(name => {
  const line = current.split('\n').filter(line => line.startsWith('  ' + name + '(')); assert.equal(line.length, 1, 'Pin method source changed: ' + name); return line[0];
}).join('\n');
replace('  restore(){', methods + '\n  restore(){');
replace('rows(this.inventory,this.selected)', 'rows(this.inventory,this.selected,this.pinState?.pinned)');
const pinStart = current.indexOf("<button class=${'pin-action'"); assert(pinStart >= 0); const pinEnd = current.indexOf('</button>', pinStart); assert(pinEnd > pinStart);
replace('<div class="row-actions">', '<div class="row-actions">' + current.slice(pinStart, pinEnd + '</button>'.length));
const hintStart = current.indexOf('    <p class="hint pin-hint">'), hintEnd = current.indexOf('    <div class="freshness">', hintStart); assert(hintStart >= 0 && hintEnd > hintStart);
replace('    <div class="freshness">', current.slice(hintStart, hintEnd) + '    <div class="freshness">');
assert(!catalog.includes('row-information') && !catalog.includes('menu-action'), 'Parallel new layout leaked into the approved release');
await writeFile(join(source, 'Web/catalog.mjs'), catalog);
// Apply only the pin identity/sort delta to the frozen original model.
let model = await readFile(join(source, 'Web/catalog-model.mjs'), 'utf8'); const liveModel = await readFile(join(pinsSource, 'Web/catalog-model.mjs'), 'utf8');
const oldSame = model.split('\n').find(line => line.startsWith('export function samePath'));
model = model.replace(oldSame, liveModel.split('\n').filter(line => /^export function (pathKey|samePath)/.test(line)).join('\n'))
  .replace('rows(inventory, selected)', 'rows(inventory, selected, pinned=new Set())')
  .replace('return {...tree,available,', 'return {...tree,pinned:pinned.has(pathKey(tree.path)),available,')
  .replace('.sort((a,b)=>{if(a.isMainWorktree', '.sort((a,b)=>{if(a.pinned!==b.pinned)return a.pinned?-1:1;if(a.isMainWorktree');
assert(model.includes('pinned.has(pathKey(tree.path))')); await writeFile(join(source, 'Web/catalog-model.mjs'), model);
const pinCss = (await readFile(join(pinsSource, 'Web/catalog.scss'), 'utf8')).split('\n').filter(line => line.startsWith('.pin-')).join('\n'); assert(pinCss.includes('.pin-action.is-pinned'));
await writeFile(join(source, 'Web/catalog.scss'), (await readFile(join(source, 'Web/catalog.scss'), 'utf8')) + '\n' + pinCss + '\n.row-actions { display:flex; flex-wrap:wrap; gap:8px; align-items:center; }\n');
execFileSync(process.execPath, ['scripts/build-plugin-ui.mjs', output, '--package', source], { stdio: 'inherit' });
await writeFile(join(target, 'plugin.json'), JSON.stringify(manifest, null, 2));
const hash = data => createHash('sha256').update(data).digest('hex'), unchanged = [];
async function check(from, prefix = '') {
  for (const entry of await readdir(from, { withFileTypes: true })) {
    const relative = prefix + entry.name;
    if (entry.isDirectory()) await check(join(from, entry.name), relative + '/');
    else if (!['plugin.json', 'ui/main.js'].includes(relative)) { const digest = hash(await readFile(join(from, entry.name))); assert.equal(hash(await readFile(join(target, relative))), digest, 'Unapproved backend/package file changed: ' + relative); unchanged.push({ path: relative, sha256: digest }); }
  }
}
await check(original);
const bundle = await readFile(join(target, 'ui/main.js'), 'utf8'); assert(bundle.includes('pin-action') && bundle.includes('commit-copy') && !bundle.includes('row-information'));
await writeFile(join(output, 'release-preparation.json'), JSON.stringify({ version, previousVersion, original, source, pinsSource, backendAndOtherFilesUnchanged: unchanged, uiSha256: hash(bundle), purpose: 'Pins-only UI update preserving current installed baseline backend/layout; no installation or parallel new layout.' }, null, 2));
console.log(`Prepared pins-only git-worktrees${version} on ${previousVersion}; original backend and package files unchanged (NOT installed): ` + target);
