// Same file set/fingerprint as the standard installer, but staging only: no
// config, installed directory, provider state or registration is changed here.
import { mkdir, readFile, writeFile, copyFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { resolve, join, dirname } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const source = resolve('opencode/plugins/wishes'), output = resolve(process.argv[2]);
const files = ['plugin.json', 'src/index.mjs', 'src/rpc.mjs', 'src/owner.mjs', 'src/reads.mjs', 'src/answer-time.mjs', 'src/tui.tsx', 'src/tui-controller.mjs', 'dist/gui-experimental.cjs'];
const manifest = JSON.parse(await readFile(join(source, 'plugin.json'), 'utf8'));
const deployment = { repositoryRoot: 'D:/Projects/boy-scout' };
const hash = createHash('sha256');
await mkdir(output);
for (const file of files) {
  const contents = await readFile(join(source, file)); hash.update(file); hash.update(contents);
  await mkdir(dirname(join(output, file)), { recursive: true }); await copyFile(join(source, file), join(output, file));
}
hash.update(JSON.stringify(deployment));
await writeFile(join(output, 'deployment.json'), JSON.stringify(deployment));
await writeFile(join(output, 'package.json'), JSON.stringify({ name: 'boy-scout-wishes', version: manifest.version, private: true, type: 'module',
  exports: { '.': './src/index.mjs', './rpc': './src/rpc.mjs', './tui': './src/tui.tsx', './gui-experimental': './dist/gui-experimental.cjs' } }, null, 2));
const release = { id: manifest.id, version: manifest.version, fingerprint: hash.digest('hex'), repositoryRoot: deployment.repositoryRoot };
await writeFile(join(output, 'release.json'), JSON.stringify(release, null, 2));
console.log(JSON.stringify({ stagedOnly: true, output, ...release }));
