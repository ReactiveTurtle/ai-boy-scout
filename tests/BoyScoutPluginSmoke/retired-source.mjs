import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
for (const file of ['src/BoyScout.Api/BoyScout.Api.csproj', 'src/BoyScout.Core/BoyScout.Core.csproj', 'src/BoyScout.Domain/BoyScout.Domain.csproj',
  'src/BoyScout.Application/BoyScout.Application.csproj', 'src/BoyScout.Infrastructure/BoyScout.Infrastructure.csproj', 'src/Common/BoyScout.Common.csproj',
  'web-ui/package.json', 'tests/BoyScout.Core.Tests/BoyScout.Core.Tests.csproj']) assert(!existsSync(file), 'Retired standalone source remains: ' + file);
const project = readFileSync('src/BoyScout.Mcp/BoyScout.Mcp.csproj', 'utf8'); assert(!/Sqlite|BoyScout\.(Domain|Application|Infrastructure)|BoyScout.Common/.test(project));
const solution = readFileSync('BoyScout.sln', 'utf8'); assert(!/BoyScout\.(Api|Core|Domain|Application|Infrastructure)|BoyScout.Common/.test(solution));
assert(existsSync('src/Plugins/BoyScout/plugin.json')); const manifest = JSON.parse(readFileSync('src/Plugins/BoyScout/plugin.json'));
assert.equal(manifest.runtimeMode, 'isolated-v1'); assert.equal(manifest.id, 'boy-scout');
const npm = JSON.parse(readFileSync('package.json')); for (const script of ['start:ui', 'publish:ui', 'build:web']) assert(!(script in npm.scripts));
console.log('PASS retired standalone UI/API/layers/tests removed; solution and MCP have no legacy storage references.');
