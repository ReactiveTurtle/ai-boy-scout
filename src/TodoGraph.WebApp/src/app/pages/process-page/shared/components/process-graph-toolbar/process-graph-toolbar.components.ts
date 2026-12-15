import { ChangeDetectionStrategy, Component, ElementRef, computed, input, output, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { IconComponent } from '../../../../../core/components/icon/icon.component';

@Component({
  selector: 'app-process-graph-toolbar', imports: [FormsModule, ButtonComponent, IconComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './process-graph-toolbar.components.html', styleUrl: './process-graph-toolbar.components.scss',
})
export class ProcessGraphToolbarComponent {
  readonly processId = input.required<string>();
  readonly processName = input.required<string>();
  readonly processes = input.required<{ id: string; name: string }[]>();
  readonly stageCount = input.required<number>();
  readonly zoomLabel = input.required<string>();
  readonly scale = input.required<number>();
  readonly busy = input(false);
  readonly dirty = input(false);
  readonly layoutError = input<string | null>(null);
  readonly addStage = output<void>();
  readonly editStage = output<void>();
  readonly addConnection = output<void>();
  readonly processEditor = output<void>();
  readonly processSelected = output<string>();
  readonly zoomIn = output<void>();
  readonly zoomOut = output<void>();
  readonly zoomTo = output<number>();
  readonly fit = output<void>();
  readonly arrange = output<'compact' | 'horizontal'>();
  readonly validateGraph = output<void>();
  readonly saveGraph = output<void>();
  readonly reloadGraph = output<void>();
  readonly presets = [.25, .5, .75, .85, 1, 1.25, 1.5, 2];
  readonly countLabel = computed(() => {
    const count = this.stageCount();
    const category = new Intl.PluralRules('ru').select(count);
    return `${count} ${category === 'one' ? 'этап' : category === 'few' ? 'этапа' : 'этапов'}`;
  });
  private readonly viewMenu = viewChild.required<ElementRef<HTMLDetailsElement>>('viewMenu');

  layout(mode: 'compact' | 'horizontal'): void {
    this.viewMenu().nativeElement.open = false;
    this.arrange.emit(mode);
  }
}
