import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { copyFileSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import path from 'node:path';

assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Run through scripts/invoke-verify.ps1.');
const [temp, cli, projectConfig] = process.argv.slice(2);
assert.ok(temp && cli, 'Supply the approved temporary directory and installed openspec.js path.');
const root = mkdtempSync(path.join(path.resolve(temp), 'hybrid-openspec-'));
const name = 'hybrid-cli-fixture-a1b2c3d4';
function command(args, cwd = root, success = true) {
  const result = spawnSync(process.execPath, [cli, ...args], {
    cwd, encoding: 'utf8', timeout: 30000, env: { ...process.env, NO_COLOR: '1', OPENSPEC_TELEMETRY_DISABLED: '1' },
  });
  if (result.error) throw result.error;
  if (success) assert.equal(result.status, 0, `openspec ${args.join(' ')}: ${result.stderr}\n${result.stdout}`);
  return JSON.parse(result.stdout);
}
function hash(file) { return createHash('sha256').update(readFileSync(file)).digest('hex'); }
try {
  // No initialization in the user's project: only this explicitly isolated test fixture owns a root.
  mkdirSync(path.join(root, 'openspec', 'changes'), { recursive: true });
  mkdirSync(path.join(root, 'openspec', 'specs'), { recursive: true });
  if (projectConfig) copyFileSync(projectConfig, path.join(root, 'openspec', 'config.yaml'));
  else writeFileSync(path.join(root, 'openspec', 'config.yaml'), 'schema: spec-driven\ncontext: |\n  Language: Russian (ru-RU)\nrules:\n  specs:\n    - Описывай проверяемое поведение.\n');
  assert.equal(command(['context', '--json']).root.path.toLowerCase(), root.toLowerCase());
  assert.ok(command(['list', '--json']).root);
  command(['new', 'change', name, '--json']);
  let status = command(['status', '--change', name, '--json']);
  assert.equal(status.schemaName, 'spec-driven');
  const changeRoot = status.changeRoot;
  assert.ok(path.relative(root, changeRoot) && !path.relative(root, changeRoot).startsWith('..'));
  const initial = command(['instructions', 'apply', '--change', name, '--json']);
  assert.equal(initial.state, 'blocked');
  assert.ok(initial.missingArtifacts.length > 0);
  const proposal = command(['instructions', 'proposal', '--change', name, '--json']);
  assert.ok(proposal.context.includes('Russian') && proposal.template && proposal.instruction);
  writeFileSync(proposal.resolvedOutputPath, '# Why\n\nПроверяем гибридный процесс на изолированном примере.\n\n## What Changes\n\n- Добавляются два проверяемых сценария.\n\n## Capabilities\n\n### New Capabilities\n- `fixture-a`: первый сценарий.\n- `fixture-b`: второй сценарий.\n\n### Modified Capabilities\n\nНет.\n\n## Impact\n\nТолько изолированные данные проверки.\n');
  const specs = command(['instructions', 'specs', '--change', name, '--json']);
  assert.ok(specs.rules.length > 0 && specs.resolvedOutputPath.includes('*'));
  for (const capability of ['fixture-a', 'fixture-b']) {
    const folder = path.join(changeRoot, 'specs', capability); mkdirSync(folder, { recursive: true });
    writeFileSync(path.join(folder, 'spec.md'), `## ADDED Requirements\n\n### Requirement: Проверяемый результат ${capability}\nСистема SHALL возвращать подтверждённый результат сценария ${capability}.\n\n#### Scenario: Успешное выполнение\n- **WHEN** выполнено согласованное действие\n- **THEN** наблюдается ожидаемый результат ${capability}\n`);
  }
  const design = command(['instructions', 'design', '--change', name, '--json']);
  writeFileSync(design.resolvedOutputPath, '## Context\n\nИзолированная проверка контрактов CLI.\n\n## Goals / Non-Goals\n\nСохранить плановые файлы и согласования; не менять продукт.\n\n## Decisions\n\nDomain и API имеют отдельные задачи, остальные слои не затронуты.\n\n## Risks / Trade-offs\n\nТест не доказывает качество решений агента.\n');
  const tasks = command(['instructions', 'tasks', '--change', name, '--json']);
  writeFileSync(tasks.resolvedOutputPath, '## 1. Domain\n\n- [ ] 1.1 Проверить первый сценарий Domain.\n\n## 2. API\n\n- [ ] 2.1 Проверить второй сценарий API.\n');
  status = command(['status', '--change', name, '--json']);
  assert.ok(status.artifacts.every(artifact => artifact.status === 'done' || artifact.status === 'skipped'));
  assert.equal(status.artifactPaths.specs.existingOutputPaths.length, 2);
  const before = command(['instructions', 'apply', '--change', name, '--json']);
  assert.equal(before.state, 'ready'); assert.equal(before.progress.total, 2); assert.equal(before.progress.complete, 0);
  assert.equal(before.contextFiles.specs.length, 2);
  const first = before.tasks[0];
  assert.equal(path.resolve(first.sourcePath), path.resolve(tasks.resolvedOutputPath));
  const lines = readFileSync(first.sourcePath, 'utf8').split('\n');
  assert.ok(lines[first.line - 1].includes(first.description));
  const planHash = hash(first.sourcePath);
  // Controlled completion updates only the CLI-selected Domain checkbox; API remains pending.
  lines[first.line - 1] = lines[first.line - 1].replace('- [ ]', '- [x]');
  writeFileSync(first.sourcePath, lines.join('\n'));
  const progress = command(['instructions', 'apply', '--change', name, '--json']);
  assert.equal(progress.progress.complete, 1); assert.equal(progress.progress.remaining, 1);
  assert.equal(progress.tasks[1].done, false); assert.notEqual(hash(first.sourcePath), planHash);
  assert.equal(command(['list', '--json']).changes.filter(change => change.name === name).length, 1, 'Resume must retain one change.');
  command(['validate', name, '--strict', '--json']);
  // Use a sibling outside the root; nested directories intentionally resolve to their ancestor's root.
  const outside = mkdtempSync(path.join(path.resolve(temp), 'hybrid-no-root-'));
  try {
    assert.equal(command(['list', '--json'], outside, false).root, null);
    assert.deepEqual(readdirSync(outside), [], 'Read-only project check created files.');
  } finally { rmSync(outside, { recursive: true, force: true }); }
  console.log('PASS actual OpenSpec CLI: project rules, task-scoped change/resume, blocked -> ready, two specs, exact task sourcePath/line, layer-bounded 1/2 progress, changed file hash, strict validation, no implicit root creation. No product implementation/LLM execution.');
} finally { rmSync(root, { recursive: true, force: true }); }
