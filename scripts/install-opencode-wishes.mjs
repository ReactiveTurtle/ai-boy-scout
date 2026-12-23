import { readFile, mkdir, writeFile, rename, copyFile } from 'node:fs/promises';
import { createHash, randomUUID } from 'node:crypto';
import { homedir } from 'node:os';
import { resolve, join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

// Local package deployment only. No npm publish, host restart or TodoGraph mutation.
const source = resolve(dirname(fileURLToPath(import.meta.url)), '../opencode/plugins/wishes');
const repositoryRoot = process.argv[2];
const expectedPrevious = process.argv[3];
if (!repositoryRoot) throw new Error('Supply the canonical queue repository root.');
const manifest = JSON.parse(await readFile(join(source, 'plugin.json'), 'utf8'));
const config = join(process.env.XDG_CONFIG_HOME ?? join(homedir(), '.config'), 'opencode', 'opencode.jsonc');
const original = await readFile(config, 'utf8');
const parsed = JSON.parse(original); // Fail closed rather than rewrite unknown JSONC or unrelated settings.
if (!Array.isArray(parsed.plugins)) throw new Error('Expected existing plugins array.');
const matches = [...original.matchAll(/"plugins"\s*:\s*\[/g)];
if (matches.length !== 1) throw new Error('Ambiguous config. No changes were made.');
const files = ['plugin.json', 'src/index.mjs', 'src/rpc.mjs', 'src/owner.mjs', 'src/reads.mjs', 'src/answer-time.mjs', 'src/tui.tsx', 'src/tui-controller.mjs', 'dist/gui-experimental.cjs'];
const hash = createHash('sha256');
for (const file of files) { hash.update(file); hash.update(await readFile(join(source, file))); }
const deployment = { repositoryRoot: resolve(repositoryRoot).replaceAll('\\', '/') };
hash.update(JSON.stringify(deployment));
const fingerprint = hash.digest('hex');
const target = join(process.env.LOCALAPPDATA, 'boy-scout-opencode', 'wishes', `${manifest.version}-${fingerprint.slice(0, 16)}`);
const packagePath = target.replaceAll('\\', '/');
const existing = parsed.plugins.filter(entry => typeof entry === 'object' && entry?.options?.boyScoutWishes === true);
if (existing.length > 1 || (existing.length === 1 && existing[0].package !== expectedPrevious) || (existing.length === 0 && expectedPrevious))
  throw new Error('Previous wishes target differs. Reconcile its original target before updating.');
if (existing.length && original.split(JSON.stringify(existing[0])).length !== 2)
  throw new Error('Previous config entry changed formatting. No automatic rewrite is allowed.');
await mkdir(target, { recursive: false }).catch(async error => {
  if (error.code !== 'ENOENT') throw error;
  await mkdir(dirname(target), { recursive: true }); await mkdir(target);
});
for (const file of files) { await mkdir(dirname(join(target, file)), { recursive: true }); await copyFile(join(source, file), join(target, file)); }
await writeFile(join(target, 'deployment.json'), JSON.stringify(deployment));
await writeFile(join(target, 'package.json'), JSON.stringify({
  name: 'boy-scout-wishes', version: manifest.version, private: true, type: 'module',
  exports: { '.': './src/index.mjs', './rpc': './src/rpc.mjs', './tui': './src/tui.tsx', './gui-experimental': './dist/gui-experimental.cjs' },
}, null, 2));
const entry = { package: packagePath, options: { repositoryRoot: resolve(repositoryRoot).replaceAll('\\', '/'), boyScoutWishes: true } };
const position = matches[0].index + matches[0][0].length;
const updated = existing.length ? original.replace(JSON.stringify(existing[0]), JSON.stringify(entry)) :
  original.slice(0, position) + '\n    ' + JSON.stringify(entry) + (parsed.plugins.length ? ',' : '') + original.slice(position);
const proof = { id: manifest.id, version: manifest.version, fingerprint, packagePath, repositoryRoot: entry.options.repositoryRoot, installedAt: new Date().toISOString() };
await writeFile(join(target, 'release.json'), JSON.stringify(proof, null, 2));
if (await readFile(config, 'utf8') !== original) throw new Error('Config changed concurrently. Prepared package retained, configuration untouched.');
const temporary = `${config}.${randomUUID()}.tmp`;
await writeFile(temporary, updated, { flag: 'wx' });
await rename(temporary, config);
console.log(JSON.stringify(proof));
