import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFile, readdir, stat, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';

// Reuse a completed standard update by another workspace session only when the
// installed backend, manifest and served UI are the verified current package.
export async function checkInstalledIdentity(base, output, { uiOnly = false } = {}) {
  const packageRoot = resolve('artifacts/todo-graph/plugins/gitlab-comments');
  const digest = bytes => createHash('sha256').update(bytes).digest('hex');
  const pairs = [
    ['GitLabComments.Plugin.dll', 'src/Plugins/GitLabComments/bin/Release/net10.0/GitLabComments.Plugin.dll'],
    // UI-only publishing intentionally preserves the installed host. Compare its
    // shared dependencies with that host, not an unrelated newer Release build.
    // The plugin backend/source, manifest and current UI checks stay identical.
    ['ModuleContracts.dll', uiOnly ? 'artifacts/todo-graph/ModuleContracts.dll' : 'src/Modules/Contracts/bin/Release/net10.0/ModuleContracts.dll'],
    ['PluginSupport.dll', uiOnly ? 'artifacts/todo-graph/PluginSupport.dll' : 'src/Plugins/Shared/bin/Release/net10.0/PluginSupport.dll'],
    ['plugin.json', 'src/Plugins/GitLabComments/plugin.json'],
    ['ui/main.js', 'artifacts/plugins-development/gitlab-comments/ui/main.js'],
  ];
  const files = [];
  for (const [relative, candidate] of pairs) {
    const actual = digest(await readFile(join(packageRoot, relative))), expected = digest(await readFile(resolve(candidate)));
    assert.equal(actual, expected, `Installed ${relative} differs from the current compiled package`);
    files.push({ relative, sha256: actual, comparedWith: candidate });
  }
  const builtAt = (await stat(join(packageRoot, 'GitLabComments.Plugin.dll'))).mtimeMs;
  for (const file of await readdir('src/Plugins/GitLabComments')) {
    if (!file.endsWith('.cs') && !file.endsWith('.csproj')) continue;
    assert((await stat(join('src/Plugins/GitLabComments', file))).mtimeMs <= builtAt, `Source ${file} changed after the installed DLL was built`);
  }
  const manifest = JSON.parse(await readFile(join(packageRoot, 'plugin.json'), 'utf8'));
  const response = await fetch(base + '/api/plugins'); assert(response.ok);
  const catalog = await response.json(), plugin = catalog.plugins.find(plugin => plugin.id === manifest.id);
  assert(plugin && plugin.version === manifest.version, 'Current runtime has not loaded the installed GitLab plugin');
  assert(!catalog.errors.some(error => error.id === manifest.id), 'Current runtime rejected the GitLab package');
   const declared = manifest.contributions.filter(contribution => ['worktree.tab', 'worktree.remarks'].includes(contribution.slot));
   assert.equal(declared.length, 1, 'One declared worktree review contribution is required');
   const expected = declared[0];
   const ui = plugin.contributions.find(contribution => contribution.slot === expected.slot && contribution.element === expected.element);
   assert(ui && ui.title === expected.title && ui.entry.split('?')[0].endsWith('/' + expected.entry), 'Runtime contribution differs from the installed manifest');
   assert.equal(plugin.contributions.filter(contribution => ['worktree.tab', 'worktree.remarks'].includes(contribution.slot)).length, 1);
   assert(!plugin.contributions.some(contribution => ['page', 'repository.toolbar', 'worktree.toolbar'].includes(contribution.slot)), 'Worktree tab must not duplicate a menu or toolbar entry');
  const served = await fetch(base + ui.entry); assert(served.ok);
  assert.equal(digest(Buffer.from(await served.arrayBuffer())), files.find(file => file.relative === 'ui/main.js').sha256, 'Runtime serves a different UI bundle');
  await writeFile(join(output, uiOnly ? 'installed-identity-ui-only.json' : 'installed-identity.json'), JSON.stringify({ passed: true,
    mode: uiOnly ? 'UI-only-on-installed-host' : 'current-compiled-backend-and-UI', packageRoot, builtAt: new Date(builtAt).toISOString(), files }, null, 2));
  return ui;
}
