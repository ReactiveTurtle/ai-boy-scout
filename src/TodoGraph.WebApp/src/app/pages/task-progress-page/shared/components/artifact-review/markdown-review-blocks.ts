import { marked, Token, Tokens, TokensList } from 'marked';

export interface MarkdownReviewBlock {
  startLine: number;
  endLine: number;
  html: string;
  codeLine: boolean;
  tableLine: boolean;
  blankLine: boolean;
  indent: number;
}

const newlines = (value: string) => value.split('\n').length - 1;
const escapeHtml = (value: string) => value.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');

// Split parsed inline tokens, not raw Markdown: emphasis/links spanning source lines retain their formatting.
function inlineRows(tokens: Token[]): Token[][] {
  const rows: Token[][] = [[]];
  for (const token of tokens) {
    let parts: Token[][];
    if (token.type === 'br') {
      parts = [[], []];
    } else if ('tokens' in token && Array.isArray(token.tokens)) {
      parts = inlineRows(token.tokens as Token[]).map(children => [{ ...token, tokens: children } as Token]);
    } else if (token.type === 'codespan' && token.raw.includes('\n')) {
      const width = /^`+/.exec(token.raw)![0].length;
      parts = token.raw.slice(width, -width).split('\n').map(text => [{ ...token, text }]);
    } else if ((token.type === 'text' || token.type === 'escape') && token.text.includes('\n')) {
      parts = (token.text as string).split('\n').map(text => [{ ...token, text }]);
    } else {
      parts = [[token]];
    }
    // Multiline HTML/image attributes can consume source lines without producing extra visible text.
    while (parts.length <= newlines(token.raw)) parts.push([]);
    rows[rows.length - 1].push(...parts[0]);
    for (const part of parts.slice(1)) rows.push(part);
  }
  return rows;
}

export function markdownReviewBlocks(source: string): MarkdownReviewBlock[] {
  const normalized = source.replace(/\r\n?/g, '\n');
  const sourceLines = normalized.split('\n');
  const tokens = marked.lexer(normalized, { gfm: true });
  const render = (token: Token) => marked.parser(Object.assign([token], { links: tokens.links }) as TokensList, { async: false, gfm: true });
  const row = (line: number, html: string, indent: number, codeLine = false, tableLine = false): MarkdownReviewBlock =>
    ({ startLine: line, endLine: line, html, codeLine, tableLine, blankLine: false, indent });
  const walk = (items: Token[], firstLine: number, indent = 0): MarkdownReviewBlock[] => {
    const rows: MarkdownReviewBlock[] = [];
    let line = firstLine;
    for (const token of items) {
      if (token.type === 'list') {
        const list = token as Tokens.List;
        let itemLine = line;
        list.items.forEach((item, index) => {
          const children = walk(item.tokens, itemLine, indent + 1);
          if (children.length) {
            const tag = list.ordered ? 'ol' : 'ul';
            const start = list.ordered ? ` start="${Number(list.start) + index}"` : '';
            const checkbox = item.task ? `<input type="checkbox" disabled${item.checked ? ' checked' : ''}> ` : '';
            children[0] = { ...children[0], indent, html: `<${tag}${start}><li>${checkbox}${children[0].html}</li></${tag}>` };
            rows.push(...children);
          }
          itemLine += newlines(item.raw);
        });
      } else if (token.type === 'blockquote') {
        rows.push(...walk((token as Tokens.Blockquote).tokens, line, indent).map(item => ({ ...item, html: `<blockquote>${item.html}</blockquote>` })));
      } else if (token.type === 'code') {
        const code = token as Tokens.Code;
        const start = line + (/^ {0,3}(?:`{3,}|~{3,})/.test(code.raw) ? 1 : 0);
        if (code.text) code.text.split('\n').forEach((text, index) => rows.push(row(start + index, `<pre><code>${escapeHtml(text) || '\n'}</code></pre>`, indent, true)));
      } else if (token.type === 'table') {
        const table = token as Tokens.Table;
        const cells = (values: Tokens.TableCell[], heading: boolean) => values.map((cell, index) => {
          const tag = heading ? 'th' : 'td';
          return `<${tag}${table.align[index] ? ` align="${table.align[index]}"` : ''}>${marked.Parser.parseInline(cell.tokens)}</${tag}>`;
        }).join('');
        rows.push(row(line, `<table><thead><tr>${cells(table.header, true)}</tr></thead></table>`, indent, false, true));
        table.rows.forEach((values, index) => rows.push(row(line + index + 2, `<table><tbody><tr>${cells(values, false)}</tr></tbody></table>`, indent, false, true)));
      } else if (token.type === 'paragraph' || token.type === 'text' || token.type === 'heading') {
        const children = Array.isArray(token['tokens']) ? token['tokens'] as Token[] : [{ type: 'text', raw: token.raw, text: token.text } as Token];
        inlineRows(children).forEach((part, index) => {
          const tag = token.type === 'heading' ? `h${(token as Tokens.Heading).depth}` : 'p';
          rows.push(row(line + index, `<${tag}>${marked.Parser.parseInline(part) || '&nbsp;'}</${tag}>`, indent));
        });
      } else if (token.type !== 'space' && token.type !== 'def') {
        rows.push(row(line, render(token), indent));
      }
      line += newlines(token.raw);
    }
    return rows;
  };
  const rows = walk(tokens, 1);
  const present = new Set(rows.map(item => item.startLine));
  sourceLines.forEach((text, index) => {
    if (!text.trim() && !present.has(index + 1)) rows.push({ ...row(index + 1, '<p>&nbsp;</p>', 0), blankLine: true });
  });
  return rows.sort((left, right) => left.startLine - right.startLine);
}
