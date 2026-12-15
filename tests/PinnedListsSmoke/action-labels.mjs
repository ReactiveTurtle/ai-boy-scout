import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');

// Source contract only. This check is not a browser interaction/accessibility test.
const project = await readFile('src/TodoGraph.WebApp/src/app/pages/projects-page/projects.page.html', 'utf8');
const catalog = await readFile('src/Plugins/GitWorktrees/Web/catalog.mjs', 'utf8');
const projectButton = project.match(/<button\b[^>]*class="pin-action"[^>]*>[\s\S]*?<\/button>/)?.[0];
const treeButton = catalog.match(/<button\b[^>]*class="copy-value pin-action"[^>]*>[\s\S]*?<\/button>/)?.[0];
assert(projectButton, 'Project pin button missing');
assert(treeButton, 'Worktree pin button missing');
assert(projectButton.includes("project.pinned ? 'Открепить' : 'Закрепить'"));
assert(projectButton.includes('[attr.aria-pressed]="project.pinned"'));
assert(projectButton.includes("'Открепить проект ' : 'Закрепить проект '"));
assert(projectButton.includes('(click)="vm.togglePin(project.id)"'));
assert(treeButton.includes("t.pinned?'Открепить':'Закрепить'"));
assert(treeButton.includes('aria-pressed=${t.pinned}'));
assert(treeButton.includes("'Открепить worktree ':'Закрепить worktree '"));
assert(treeButton.includes('@click=${()=>this.togglePin(t)}'));
assert(!treeButton.includes('tg-button-label'));
assert(catalog.indexOf(treeButton) < catalog.indexOf('<span class="worktree-name">', catalog.indexOf('renderRow(t)')));
assert(catalog.includes('<tg-alert class="pin-error"'));
console.log('PASS source contracts: explicit pin/unpin labels, retained pressed state, object-specific accessible names and existing handlers. Browser not checked.');
