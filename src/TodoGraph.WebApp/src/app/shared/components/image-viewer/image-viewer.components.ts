import { Component, ElementRef, OnDestroy, afterNextRender, computed, input, output, signal, viewChild } from '@angular/core';
import { ButtonComponent } from '../../../core/components/button/button.component';
import { ProjectTaskImageViewModel } from '../../models/todo-graph.models';

@Component({
  selector: 'app-image-viewer', imports: [ButtonComponent],
  templateUrl: './image-viewer.components.html', styleUrl: './image-viewer.components.scss',
})
export class ImageViewerComponent implements OnDestroy {
  readonly images = input.required<readonly ProjectTaskImageViewModel[]>();
  readonly initialImageId = input.required<string>();
  readonly closed = output<void>();
  private readonly dialog = viewChild<ElementRef<HTMLDialogElement>>('dialog');
  private readonly selectedId = signal<string | null>(null);
  readonly failedId = signal<string | null>(null);
  readonly index = computed(() => Math.max(0, this.images().findIndex(image => image.id === (this.selectedId() ?? this.initialImageId()))));
  readonly current = computed(() => this.images()[this.index()] ?? null);

  constructor() {
    afterNextRender(() => this.dialog()?.nativeElement.showModal());
  }

  move(delta: number): void {
    const index = this.index() + delta;
    if (index < 0 || index >= this.images().length) return;
    this.selectedId.set(this.images()[index].id);
    const dialog = this.dialog()?.nativeElement;
    const active = dialog?.ownerDocument.activeElement;
    if (index === 0 && active?.matches('.previous') || index === this.images().length - 1 && active?.matches('.next'))
      dialog?.querySelector<HTMLButtonElement>('button')?.focus();
  }

  key(event: KeyboardEvent): void {
    if (event.altKey || event.ctrlKey || event.metaKey) return;
    if (event.key === 'Tab') {
      const dialog = this.dialog()?.nativeElement;
      const buttons = dialog?.querySelectorAll<HTMLButtonElement>('button:not([disabled])');
      if (!buttons?.length) return;
      const first = buttons[0];
      const last = buttons[buttons.length - 1];
      const active = dialog?.ownerDocument.activeElement;
      if (event.shiftKey && active === first) { event.preventDefault(); last.focus(); }
      else if (!event.shiftKey && active === last) { event.preventDefault(); first.focus(); }
    }
    if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
      event.preventDefault();
      this.move(event.key === 'ArrowLeft' ? -1 : 1);
    }
  }

  cancel(event: Event): void { event.preventDefault(); this.close(); }

  backdrop(event: MouseEvent): void {
    const dialog = this.dialog()?.nativeElement;
    if (!dialog || event.target !== dialog) return;
    const rect = dialog.getBoundingClientRect();
    if (event.clientX < rect.left || event.clientX > rect.right || event.clientY < rect.top || event.clientY > rect.bottom) this.close();
  }

  close(): void { this.dialog()?.nativeElement.close(); this.closed.emit(); }
  ngOnDestroy(): void { this.dialog()?.nativeElement.close(); }
}
