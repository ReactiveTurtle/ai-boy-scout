import { createLowlight } from 'lowlight';
import typescript from 'highlight.js/lib/languages/typescript';
import javascript from 'highlight.js/lib/languages/javascript';
import csharp from 'highlight.js/lib/languages/csharp';
import xml from 'highlight.js/lib/languages/xml';
import json from 'highlight.js/lib/languages/json';
import css from 'highlight.js/lib/languages/css';
import scss from 'highlight.js/lib/languages/scss';
import yaml from 'highlight.js/lib/languages/yaml';
import sql from 'highlight.js/lib/languages/sql';
import powershell from 'highlight.js/lib/languages/powershell';
import bash from 'highlight.js/lib/languages/bash';
import markdown from 'highlight.js/lib/languages/markdown';
import ini from 'highlight.js/lib/languages/ini';
import dockerfile from 'highlight.js/lib/languages/dockerfile';
import type { DiffRowViewModel } from './task-diff-document.view-model';

const lowlight = createLowlight({ typescript, javascript, csharp, xml, json, css, scss, yaml, sql, powershell, bash, markdown, ini, dockerfile });
const extensions: Record<string, string> = { ts: 'typescript', tsx: 'typescript', mts: 'typescript', cts: 'typescript', js: 'javascript', jsx: 'javascript', mjs: 'javascript', cjs: 'javascript',
  cs: 'csharp', csx: 'csharp', xml: 'xml', html: 'xml', htm: 'xml', svg: 'xml', resx: 'xml', csproj: 'xml', props: 'xml', targets: 'xml', xaml: 'xml',
  json: 'json', jsonc: 'json', css: 'css', scss: 'scss', yml: 'yaml', yaml: 'yaml', sql: 'sql', ps1: 'powershell', psm1: 'powershell', psd1: 'powershell',
  sh: 'bash', bash: 'bash', md: 'markdown', ini: 'ini', toml: 'ini' };
const labels: Record<string, string> = { typescript: 'TypeScript', javascript: 'JavaScript', csharp: 'C#', xml: 'XML / HTML', json: 'JSON', css: 'CSS', scss: 'SCSS',
  yaml: 'YAML', sql: 'SQL', powershell: 'PowerShell', bash: 'Shell', markdown: 'Markdown', ini: 'INI / TOML', dockerfile: 'Dockerfile' };
type Token = { text: string; classes: string };
interface Node { type: string; value?: string; properties?: { className?: unknown }; children?: readonly Node[]; }
export interface DiffSyntaxViewModel { rows: DiffRowViewModel[]; language: string | null; note: string | null; }
function language(path: string): string | null {
  const name = path.split('/').at(-1)!.toLowerCase();
  return name === 'dockerfile' || name.startsWith('dockerfile.') ? 'dockerfile' : extensions[name.split('.').at(-1)!] ?? null;
}

function tokenize(source: readonly string[], grammar: string | null): Token[][] {
  if (!grammar) return source.map(text => [{ text, classes: '' }]);
  if (source.some(line => line.length > 8000) || source.reduce((count, line) => count + line.length + 1, 0) > 100_000) throw new RangeError('highlight budget');
  const lines: Token[][] = [[]]; let tokenCount = 0;
  function walk(node: Node, parents: readonly string[]): void {
    if (node.type === 'text') {
      const parts = (node.value ?? '').split('\n');
      parts.forEach((text, index) => {
        if (index) lines.push([]);
        if (text) {
          if (++tokenCount > 10_000) throw new RangeError('token budget');
          lines.at(-1)!.push({ text, classes: parents.join(' ') });
        }
      });
    } else if (node.type === 'root' || node.type === 'element') {
      const own = Array.isArray(node.properties?.className) ? node.properties.className.filter((item): item is string => typeof item === 'string' && /^[a-zA-Z][\w-]*$/.test(item)) : [];
      for (const child of node.children ?? []) walk(child, [...parents, ...own]);
    } else throw new Error('Unexpected syntax node');
  }
  walk(lowlight.highlight(grammar, source.join('\n')), []);
  if (lines.length !== source.length || lines.some((tokens, index) => tokens.map(token => token.text).join('') !== source[index])) throw new Error('Syntax changed source text');
  return lines;
}

// Diff hunks are fragments, not reconstructed full files. Never carry lexical state across omitted ranges,
// and never mix removed lines into the current side's grammar state. Context uses the current/new side.
export function taskDiffSyntax(file: { path: string; oldPath: string | null }, sourceRows: readonly DiffRowViewModel[]): DiffSyntaxViewModel {
  const current = language(file.path), previous = language(file.oldPath ?? file.path);
  const result: DiffSyntaxViewModel = { rows: [...sourceRows], language: current ? labels[current] : previous ? labels[previous] : null, note: null };
  if (!current && !previous) return result;
  let group: number[] = [];
  function flush(): void {
    if (!group.length) return;
    try {
      const oldIds = group.filter(index => sourceRows[index].kind !== 'added'), newIds = group.filter(index => sourceRows[index].kind !== 'deleted');
      const oldTokens = oldIds.length ? tokenize(oldIds.map(index => sourceRows[index].text), previous) : [];
      const newTokens = newIds.length ? tokenize(newIds.map(index => sourceRows[index].text), current) : [];
      oldIds.forEach((row, index) => { if (sourceRows[row].kind === 'deleted') result.rows[row] = { ...sourceRows[row], tokens: oldTokens[index] }; });
      newIds.forEach((row, index) => { result.rows[row] = { ...sourceRows[row], tokens: newTokens[index] }; });
    } catch (error) { result.note = error instanceof RangeError ? 'Подсветка ограничена: большой фрагмент. Текст показан полностью.' : 'Подсветка фрагмента недоступна. Исходный текст сохранён.'; }
    group = [];
  }
  sourceRows.forEach((row, index) => {
    if (row.kind === 'hunk') { flush(); } else if (row.kind !== 'note') group.push(index);
  });
  flush(); return result;
}
