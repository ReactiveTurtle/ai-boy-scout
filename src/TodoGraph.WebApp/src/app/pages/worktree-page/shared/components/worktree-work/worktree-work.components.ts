import { Component, ElementRef, Injector, afterNextRender, effect, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { MarkdownComponent } from '../../../../../shared/components/markdown/markdown.components';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { WorktreeWorkViewModel } from '../../../entities/worktree-work.view-model';

@Component({ selector: 'app-worktree-work', imports: [RouterLink, ButtonComponent, MarkdownComponent, IconComponent],
  templateUrl: './worktree-work.components.html', styleUrl: './worktree-work.components.scss' })
export class WorktreeWorkComponent {
  readonly vm = input.required<WorktreeWorkViewModel>();
  readonly processPickerRequest = input(0);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  constructor() {
    effect(() => {
      this.processPickerRequest();
      if (this.vm().panel() === 'start' && !this.vm().catalogLoading()) afterNextRender(() => {
        const process = this.host.nativeElement.querySelector<HTMLElement>('.process-picker');
        if (process) {
          process.scrollIntoView({ block: 'nearest' });
          process.querySelector<HTMLSelectElement>('select')?.focus({ preventScroll: true });
        }
      }, { injector: this.injector });
    });
  }
}
