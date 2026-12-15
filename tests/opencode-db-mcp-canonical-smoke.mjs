import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { homedir } from 'node:os';
import path from 'node:path';
import { stripTypeScriptTypes } from 'node:module';
import vm from 'node:vm';

// Execute the installed plugin with an in-memory registry: no real secrets or DB access.
const pluginPath = path.join(homedir(), '.config/opencode/plugins/db-mcp.ts');
const source = stripTypeScriptTypes(readFileSync(pluginPath, 'utf8'));
const main = 'C:\\projects\\service-management';
const registry = {
  projects: [{
    path: main,
    connections: {
      db_local_postgresql: {
        environment: { DBMCP_ACCESS_MODE: 'read-only' },
        secretFiles: { TEST_SECRET: '~/fake-secret' },
      },
    },
  }],
};
const context = vm.createContext({});
const imports = {
  '@opencode/plugin': { Plugin: { define: value => value } },
  'node:fs': {
    readFileSync(file) {
      if (file.endsWith('projects.json')) return JSON.stringify(registry);
      if (file.endsWith('instructions.md')) return 'Database access rules';
      if (file.endsWith('fake-secret')) return 'fake-value\n';
      throw new Error(`Unexpected read: ${file}`);
    },
  },
  'node:os': { homedir },
  'node:path': { default: path },
};
const plugin = new vm.SourceTextModule(source, { context });
await plugin.link(specifier => {
  const values = imports[specifier];
  assert.ok(values, `Unexpected import: ${specifier}`);
  return new vm.SyntheticModule(Object.keys(values), function () {
    for (const [key, value] of Object.entries(values)) this.setExport(key, value);
  }, { context });
});
await plugin.evaluate();

for (const [label, directory, canonical, expected] of [
  ['sibling worktree', 'C:\\projects\\sm-34759', main, true],
  ['main checkout', main, main, true],
  ['nested worktree directory', 'C:\\projects\\sm-34759\\src', main, true],
  ['case and separators', 'C:/projects/sm-34759', 'c:/PROJECTS/service-management', true],
  ['unrelated repository', 'C:\\projects\\other', 'C:\\projects\\other', false],
  ['path prefix is not a match', `${main}-other`, `${main}-other`, false],
  ['worktree path does not override canonical', main, 'C:\\projects\\other', false],
]) {
  const servers = new Map();
  const hooks = [];
  await plugin.namespace.default.setup({
    location: { directory, project: { canonical } },
    mcp: { async transform(callback) { callback({ set: (name, config) => servers.set(name, config) }); } },
    session: { async hook(name, callback) { hooks.push({ name, callback }); } },
  });
  assert.equal(servers.has('db_local_postgresql'), expected, label);
  assert.equal(hooks.length, expected ? 1 : 0, `${label}: rules`);
  if (expected) {
    const server = servers.get('db_local_postgresql');
    assert.equal(server.cwd, canonical, `${label}: MCP process directory`);
    assert.equal(server.environment.DBMCP_ACCESS_MODE, 'read-only');
    assert.equal(server.environment.TEST_SECRET, 'fake-value');
    assert.equal(server.disabled, false);
    const event = { system: [] };
    hooks[0].callback(event);
    assert.equal(event.system[0].text, 'Database access rules');
  }
  console.log(`PASS ${label}`);
}
