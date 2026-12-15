import { Component, ElementRef, effect, input, signal, viewChild } from '@angular/core';
import type { RemarkSourceConnection } from '../../../../../shared/plugins/remarks/remark-source-connection';
import type { RemarkCardPanelKind, RemarkPanelKind } from '../../../../../shared/plugins/remarks/remark-source.interface';

@Component({ selector: 'app-remark-source-panel', templateUrl: './remark-source-panel.components.html', styleUrl: './remark-source-panel.components.scss' })
export class RemarkSourcePanelComponent {
  readonly source = input.required<RemarkSourceConnection>();
  readonly remarkKey = input.required<string>();
  readonly kind = input.required<RemarkPanelKind | RemarkCardPanelKind>();
  readonly vm = { error: signal<string | null>(null) };
  private readonly target = viewChild<ElementRef<HTMLElement>>('target');
  constructor() {
    effect(onCleanup => {
      const target = this.target(); if (!target) return;
      const source = this.source(), panel = source.createPanel(this.remarkKey(), this.kind());
      this.vm.error.set(panel ? null : 'Панель источника недоступна. Перечитайте источник замечаний и откройте её снова.');
      if (panel) { target.nativeElement.append(panel); onCleanup(() => source.releasePanel(panel)); }
    });
  }
}
