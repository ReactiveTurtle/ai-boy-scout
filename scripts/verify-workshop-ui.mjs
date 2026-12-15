// Compiler glue only: never import/evaluate package source, scripts or build config.
import { readFile, writeFile, mkdir, realpath, stat } from 'node:fs/promises';
import { resolve, relative, dirname, basename, extname, join, sep, isAbsolute } from 'node:path';
import { pathToFileURL, fileURLToPath } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [source, output, originalSource] = process.argv.slice(2).map(value => resolve(value));
const modules = resolve(import.meta.dirname, '../src/TodoGraph.WebApp/node_modules');
const platform = resolve(import.meta.dirname, '..'), uiSdk = join(platform, 'src/Plugins/UI');
const tokens = join(platform, 'src/TodoGraph.WebApp/src/app/tokens.scss'), typography = join(platform, 'src/ui/_typography.scss');
const codeSyntax = join(platform, 'src/ui/_code-syntax.scss');
// Fixed transitive implementation of the public AI-picker. Never trust src/ui
// as a directory: other host modules are not a plugin compilation capability.
const sharedTs = new Set(['ai-profile-controller.ts', 'ai-model-preferences.ts'].map(name => join(platform, 'src/ui', name)));
const packageLock = JSON.parse(await readFile(join(modules, '../package-lock.json'), 'utf8'));
const runtimePackages = new Set(Object.entries(packageLock.packages).filter(([key, value]) => key.startsWith('node_modules/') && !value.dev).map(([key]) => key.slice('node_modules/'.length)));
const { build } = await import(pathToFileURL(join(modules, 'esbuild/lib/main.js')));
const sass = await import(pathToFileURL(join(modules, 'sass/sass.node.mjs')));
const manifest = JSON.parse(await readFile(join(source, 'plugin.json'), 'utf8'));
const within = (root, path) => { const rel = relative(root, path); return rel && !rel.startsWith(`..${sep}`) && rel !== '..' && !isAbsolute(rel); };
const packageName = value => value.startsWith('@') ? value.split(/[\\/]/).slice(0, 2).join('/') : value.split(/[\\/]/)[0];
const allowed = value => runtimePackages.has(packageName(value));
const trustedSdk = path => within(uiSdk, path) || path === tokens || path === typography || path === codeSyntax || sharedTs.has(path);
const trustedCandidate = path => trusted(path) || !extname(path) && sharedTs.has(path + '.ts');
const trusted = path => trustedSdk(path) || within(modules, path) && allowed(relative(modules, path));
async function checked(path) { const actual = await realpath(path); if (!within(source, actual) && !trusted(actual)) throw new Error(`Import outside snapshot/approved UI SDK: ${path}`); return actual; }
const originalTarget = (from, imported) => within(source, from) ? resolve(originalSource, relative(source, dirname(from)), imported) : null;
async function compileScss(path, text) {
  const paths = new Map();
  const canonical = value => { const url = new URL(pathToFileURL(value).href.replace(/^file:/, 'workshop:')); paths.set(url.href, value); return url; };
  return (await sass.compileStringAsync(text, { url: canonical(path), style: 'compressed', importers: [{
    async canonicalize(url, context) {
      const from = paths.get(context.containingUrl?.href) ?? path;
      let candidates;
      if (paths.has(url)) return new URL(url);
      if (url.startsWith('workshop:')) {
        const target = fileURLToPath(new URL(url.replace(/^workshop:/, 'file:')));
        candidates = [target, originalTarget(from, relative(dirname(from), target))].filter(Boolean);
      }
      else if (url === 'todograph:tokens') candidates = [tokens];
      else if (url === 'todograph:typography') candidates = [typography];
      else {
        if (/^[a-z][a-z0-9+.-]*:/i.test(url)) return null;
        candidates = [resolve(dirname(from), url), originalTarget(from, url)].filter(Boolean);
      }
      for (const candidate of candidates) {
        for (const file of [candidate, candidate + '.scss', join(dirname(candidate), '_' + basename(candidate)), join(dirname(candidate), '_' + basename(candidate) + '.scss'), join(candidate, '_index.scss')]) {
          if (!within(source, file) && !trustedSdk(file)) continue;
          try { if (!(await stat(file)).isFile()) continue; } catch { continue; }
          const safe = await checked(file); if (extname(safe) !== '.scss') throw new Error('Only local/read-only SDK SCSS imports are supported.');
          return canonical(safe);
        }
      }
      return null;
    },
    async load(url) { const file = paths.get(url.href); if (!file) throw new Error('Unknown Sass module.'); return { contents: await readFile(await checked(file), 'utf8'), syntax: 'scss' }; },
  }] })).css;
}
for (const entry of new Set(manifest.contributions.map(item => item.entry))) {
  if (!/^ui\/[a-zA-Z0-9_.-]+\.js$/.test(entry)) throw new Error('Supported UI entry: ui/<name>.js. No absolute/traversal paths.');
  let input = join(source, entry);
  try { await stat(input); } catch { if (entry !== 'ui/main.js') throw new Error(`Missing source ${entry}`); input = join(source, 'Web/main.mjs'); }
  input = await checked(input);
  const result = await build({ entryPoints: [input], bundle: true, write: false, format: 'esm', platform: 'browser', target: 'es2022', nodePaths: [modules], define: { 'process.env.NODE_ENV': '"production"' }, tsconfigRaw: {}, logLevel: 'warning',
    plugins: [{ name: 'host-snapshot-boundary', setup(builder) {
      builder.onResolve({ filter: /.*/ }, async args => {
        if (args.pluginData?.hostResolving) return;
        if (args.path.startsWith('todograph:ui/')) {
          const target = resolve(uiSdk, args.path.slice('todograph:ui/'.length));
          if (!within(uiSdk, target)) throw new Error('UI SDK traversal is not allowed.');
          return { path: await checked(target) };
        }
        if (/^(https?:|file:|node:|data:)/i.test(args.path)) throw new Error('External imports are not supported by the offline checker.');
        if (args.kind !== 'entry-point' && !args.path.startsWith('.') && !isAbsolute(args.path) && !allowed(args.path)) throw new Error(`Only local modules and installed Lit SDK imports are supported: ${args.path}`);
        let importPath = args.path;
        const candidate = isAbsolute(args.path) ? args.path : args.path.startsWith('.') ? resolve(args.resolveDir, args.path) : null;
        if (candidate && !within(source, candidate) && !trustedCandidate(candidate)) {
          const mapped = originalTarget(args.importer, args.path);
          if (!mapped || !trustedSdk(mapped)) throw new Error('Import escapes the verification boundary.');
          importPath = mapped;
        }
        const resolved = await builder.resolve(importPath, { kind: args.kind, resolveDir: args.resolveDir, importer: args.importer, pluginData: { hostResolving: true } });
        if (resolved.errors.length) return { errors: resolved.errors };
        if (resolved.external) throw new Error('External module was not compiled.');
        return { path: await checked(resolved.path) };
      });
      builder.onLoad({ filter: /.*/ }, async args => {
        const path = await checked(args.path), extension = extname(path);
        if (!['.mjs', '.js', '.ts', '.json', '.css', '.scss'].includes(extension)) throw new Error(`Unsupported UI input: ${extension}`);
        const text = await readFile(path, 'utf8');
        if (extension === '.scss') return { contents: `export default ${JSON.stringify(await compileScss(path, text))}`, loader: 'js', resolveDir: dirname(path) };
        const loader = ({ '.mjs':'js', '.js':'js', '.ts':'ts', '.json':'json', '.css':'text' })[extension];
        if (!loader) throw new Error(`Unsupported UI input: ${extension}`);
        return { contents: text, loader, resolveDir: dirname(path) };
      });
    } }] });
  if (result.outputFiles.length !== 1) throw new Error('Expected one ESM bundle.');
  const target = join(output, entry); await mkdir(dirname(target), { recursive: true }); await writeFile(target, result.outputFiles[0].contents);
  console.log(`PASS UI compilation: ${entry}; not a browser/E2E check.`);
}
