import { Component, ElementRef, Injector, afterNextRender, effect, inject, input, output, OnDestroy } from '@angular/core';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { MarkdownComponent } from '../../../../../shared/components/markdown/markdown.components';
import { WorkshopInspectionView } from '../../../entities/workshop-inspection.view-model';

@Component({ selector: 'app-workshop-inspector', imports: [IconComponent, MarkdownComponent],
  host: { tabindex: '-1', role: 'region', 'aria-label': 'Детали работы', '(keydown.escape)': 'escape($event)' },
  templateUrl: './workshop-inspector.components.html', styleUrl: './workshop-inspector.components.scss' })
export class WorkshopInspectorComponent implements OnDestroy {
  readonly vm = input.required<WorkshopInspectionView>();
  readonly close = output<void>(); readonly retry = output<void>(); readonly selectFile = output<string>();
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  private opener: HTMLElement | null = null;
  private shown = '';
  constructor() {
    effect(() => {
      const key = this.vm().key;
      if (key === this.shown) return;
      this.shown = key;
      const active = this.host.nativeElement.ownerDocument.activeElement;
      if (active instanceof HTMLElement && !this.host.nativeElement.contains(active)) this.opener = active;
      afterNextRender(() => this.host.nativeElement.focus({ preventScroll: false }), { injector: this.injector });
    });
  }
  escape(event: Event): void { event.preventDefault(); event.stopPropagation(); this.requestClose(); }
  requestClose(): void { this.restoreFocus(); this.close.emit(); }
  ngOnDestroy(): void { this.restoreFocus(); }
  private restoreFocus(): void {
    const active = this.host.nativeElement.ownerDocument.activeElement;
    if (this.host.nativeElement.contains(active) && this.opener?.isConnected) this.opener.focus();
  }
}
