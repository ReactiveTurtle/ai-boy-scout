import { signal } from '@angular/core';
import type { DiffRowViewModel } from '../../../shared/git-diff/entities/task-diff-document.view-model';

/** Original saved text owns copy semantics; syntax is presentation only. */
export class ReviewCodeViewModel {
  readonly rows = signal<DiffRowViewModel[]>([]);
  readonly language = signal<string | null>(null);
  readonly syntaxNote = signal<string | null>(null);
  readonly syntaxUnavailable = signal(false);
  readonly highlighting = signal(false);
  readonly copyState = signal<'idle' | 'copying' | 'copied' | 'failed'>('idle');
  readonly lineDigits: number;
  private disposed = false;

  constructor(readonly path: string, readonly text: string, readonly firstLine: number) {
    this.rows.set(text.split('\n').map((text, index) => ({ id: index, kind: 'context', marker: '',
      oldLine: firstLine + index, newLine: firstLine + index, text, tokens: [{ text, classes: '' }] })));
    this.lineDigits = String(firstLine + this.rows().length - 1).length;
  }

  async prepare(): Promise<void> {
    if (this.disposed || this.highlighting()) return;
    this.highlighting.set(true);
    try {
      const { taskDiffSyntax } = await import('../../../shared/git-diff/entities/task-diff-syntax');
      if (this.disposed) return;
      const result = taskDiffSyntax({ path: this.path, oldPath: null }, this.rows());
      this.rows.set(result.rows); this.language.set(result.language); this.syntaxNote.set(result.note); this.syntaxUnavailable.set(false);
    } catch {
      if (!this.disposed) { this.syntaxUnavailable.set(true); this.syntaxNote.set('Подсветка недоступна. Исходный код показан полностью.'); }
    } finally { if (!this.disposed) this.highlighting.set(false); }
  }

  async copy(): Promise<void> {
    if (this.disposed || this.copyState() === 'copying') return;
    this.copyState.set('copying');
    try {
      if (!navigator.clipboard?.writeText) throw new Error('Clipboard unavailable');
      await navigator.clipboard.writeText(this.text);
      if (!this.disposed) this.copyState.set('copied');
    } catch { if (!this.disposed) this.copyState.set('failed'); }
  }

  dispose(): void { this.disposed = true; }
}
