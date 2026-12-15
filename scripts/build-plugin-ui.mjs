import { readdir, readFile, mkdir } from 'node:fs/promises';
import { resolve, join, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1 or the standard update command.');
const modules = resolve('src/TodoGraph.WebApp/node_modules');
const { build } = await import(pathToFileURL(join(modules, 'esbuild/lib/main.js')));
const sass = await import(pathToFileURL(join(modules, 'sass/sass.node.mjs')));
const output = resolve(process.argv[2] ?? 'artifacts/plugin-ui');
const uiSdk = resolve('src/Plugins/UI');
const sassSdk = { 'todograph:tokens': resolve('src/TodoGraph.WebApp/src/app/tokens.scss'), 'todograph:typography': resolve('src/ui/_typography.scss') };
const packageIndex = process.argv.indexOf('--package');
if (packageIndex >= 0 && !process.argv[packageIndex + 1]) throw new Error('--package requires an explicit source folder.');
const folders = packageIndex >= 0 ? [resolve(process.argv[packageIndex + 1])] : (await readdir('src/Plugins')).map(name => resolve('src/Plugins', name));
for (const folder of folders) {
  let manifest;
  try { manifest = JSON.parse(await readFile(join(folder, 'plugin.json'), 'utf8')); } catch (error) { if (error.code === 'ENOENT' && packageIndex < 0) continue; throw error; }
  const target = join(output, manifest.id, 'ui'); await mkdir(target, { recursive: true });
  await build({ entryPoints: [join(folder, 'Web/main.mjs')], outfile: join(target, 'main.js'), bundle: true, format: 'esm', platform: 'browser', minify: true,
    nodePaths: [modules], define: { 'process.env.NODE_ENV': '"production"' }, plugins: [{ name: 'plugin-sass', setup(builder) {
      builder.onResolve({ filter: /^todograph:ui\// }, args => {
        const path = resolve(uiSdk, args.path.slice('todograph:ui/'.length));
        if (!path.startsWith(uiSdk + sep)) throw new Error('UI SDK path escapes its directory.');
        return { path };
      });
      builder.onLoad({ filter: /\.scss$/ }, args => ({ contents: `export default ${JSON.stringify(sass.compile(args.path, { style: 'compressed', importers: [{ findFileUrl: url => sassSdk[url] ? pathToFileURL(sassSdk[url]) : null }] }).css)}`, loader: 'js' }));
    } }] });
  console.log('Built plugin UI: ' + manifest.id);
}
