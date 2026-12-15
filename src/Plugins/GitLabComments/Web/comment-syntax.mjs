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

const lowlight = createLowlight({ typescript, javascript, csharp, xml, json, css, scss, yaml, sql, powershell, bash, markdown, ini, dockerfile });
const extensions = { ts: 'typescript', tsx: 'typescript', mts: 'typescript', cts: 'typescript', js: 'javascript', jsx: 'javascript', mjs: 'javascript', cjs: 'javascript',
  cs: 'csharp', csx: 'csharp', html: 'xml', htm: 'xml', xml: 'xml', svg: 'xml', resx: 'xml', csproj: 'xml', props: 'xml', targets: 'xml', xaml: 'xml',
  json: 'json', jsonc: 'json', css: 'css', scss: 'scss', yaml: 'yaml', yml: 'yaml', sql: 'sql', ps1: 'powershell', psm1: 'powershell', psd1: 'powershell',
  sh: 'bash', bash: 'bash', md: 'markdown', ini: 'ini', toml: 'ini' };
const cache = new Map();

// Bounded original snippets only. Return text/class tokens, never trusted HTML.
export function commentSyntax(path, source) {
  const name = (path ?? '').split('/').at(-1).toLowerCase();
  const language = name === 'dockerfile' || name.startsWith('dockerfile.') ? 'dockerfile' : extensions[name.split('.').at(-1)];
  const plain = () => source.map(text => [{ text, classes: '' }]);
  if (!language || source.some(text => text.length > 8000) || source.reduce((size, text) => size + text.length + 1, 0) > 32000) return plain();
  const key = language + '\0' + source.join('\n');
  if (cache.has(key)) return cache.get(key);
  let result;
  try {
    const lines = [[]]; let count = 0;
    function walk(node, parents = []) {
      if (node.type === 'text') {
        node.value.split('\n').forEach((text, index) => {
          if (index) lines.push([]);
          if (text) { if (++count > 4096) throw new RangeError('Syntax token budget'); lines.at(-1).push({ text, classes: parents.join(' ') }); }
        });
      } else if (node.type === 'root' || node.type === 'element') {
        const classes = (node.properties?.className ?? []).filter(value => typeof value === 'string' && /^[a-zA-Z][\w-]*$/.test(value));
        for (const child of node.children ?? []) walk(child, [...parents, ...classes]);
      } else throw new Error('Unexpected syntax node');
    }
    walk(lowlight.highlight(language, source.join('\n')));
    if (lines.length !== source.length || lines.some((tokens, index) => tokens.map(token => token.text).join('') !== source[index])) throw new Error('Syntax changed source text');
    result = lines;
  } catch { result = plain(); }
  if (cache.size >= 64) cache.delete(cache.keys().next().value);
  cache.set(key, result); return result;
}
