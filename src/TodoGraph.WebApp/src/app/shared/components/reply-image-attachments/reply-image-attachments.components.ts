import { Component, ElementRef, computed, effect, input, output, signal, viewChild } from '@angular/core';
import { ButtonComponent } from '../../../core/components/button/button.component';
import { ImageViewerComponent } from '../image-viewer/image-viewer.components';
import { attachmentFileSize } from './reply-image-attachments.format';

@Component({
  selector: 'app-reply-image-attachments', imports: [ButtonComponent, ImageViewerComponent],
  templateUrl: './reply-image-attachments.components.html', styleUrl: './reply-image-attachments.components.scss',
})
export class ReplyImageAttachmentsComponent {
  readonly files = input.required<readonly File[]>();
  readonly disabled = input(false);
  readonly compact = input(false);
  readonly layout = input<'tiles' | 'rows'>('tiles');
  readonly filesChange = output<readonly File[]>();
  readonly error = signal<string | null>(null);
  readonly previews = signal<{ file: File; url: string; sizeLabel: string; exactSize: string }[]>([]);
  readonly openedId = signal<string | null>(null);
  readonly viewerImages = computed(() => this.previews().map(image => ({ id: image.url, fileName: image.file.name, url: image.url })));
  private readonly picker = viewChild<ElementRef<HTMLInputElement>>('picker');
  openPicker(): void { if (!this.disabled()) this.picker()?.nativeElement.click(); }

  constructor() {
    effect(onCleanup => {
      const previews = this.files().map(file => ({ file, url: URL.createObjectURL(file), sizeLabel: attachmentFileSize(file.size),
        exactSize: 'Размер в байтах: ' + file.size.toLocaleString('ru-RU') }));
      this.previews.set(previews);
      onCleanup(() => previews.forEach(item => URL.revokeObjectURL(item.url)));
    });
  }

  choose(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.add(Array.from(input.files ?? []));
    input.value = '';
  }

  paste(event: ClipboardEvent): void {
    if (this.disabled()) return;
    const files = Array.from(event.clipboardData?.items ?? []).filter(item => item.kind === 'file').map(item => item.getAsFile()).filter((file): file is File => !!file);
    if (!files.length) return;
    event.preventDefault();
    this.add(files);
  }

  dragOver(event: DragEvent): void {
    if (!event.dataTransfer?.types.includes('Files')) return;
    event.preventDefault();
    event.dataTransfer.dropEffect = this.disabled() ? 'none' : 'copy';
  }

  drop(event: DragEvent): void {
    const files = Array.from(event.dataTransfer?.files ?? []);
    if (!files.length) return;
    event.preventDefault();
    this.add(files);
  }

  remove(file: File): void {
    if (this.disabled()) return;
    this.filesChange.emit(this.files().filter(item => item !== file));
    this.error.set(null);
  }

  private add(files: readonly File[]): void {
    if (this.disabled()) return;
    if (files.some(file => !['image/png', 'image/jpeg', 'image/webp'].includes(file.type))) {
      this.error.set('Поддерживаются только PNG, JPEG и WebP.'); return;
    }
    if (files.some(file => file.size === 0 || file.size > 10 * 1024 * 1024)) {
      this.error.set('Каждое изображение должно быть размером от 1 байта до 10 МБ.'); return;
    }
    const next = [...this.files(), ...files];
    if (next.reduce((total, file) => total + file.size, 0) > 25 * 1024 * 1024) {
      this.error.set('Общий размер изображений не должен превышать 25 МБ.'); return;
    }
    this.error.set(null);
    this.filesChange.emit(next);
  }
}
