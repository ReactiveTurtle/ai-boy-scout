import { Component, ElementRef, Injector, afterNextRender, effect, inject, input } from '@angular/core';
import { TaskSupplementsViewModel } from '../../../entities/task-supplements.view-model';
import { PluginSlotComponent } from '../../../../../shared/plugins/plugin-slot/plugin-slot.components';

@Component({ selector: 'app-task-supplements', imports: [PluginSlotComponent],
  templateUrl: './task-supplements.components.html', styleUrl: './task-supplements.components.scss' })
export class TaskSupplementsComponent {
  readonly vm = input.required<TaskSupplementsViewModel>();
  readonly canSubmit = input.required<boolean>();
  readonly attentionKey = input('');
  readonly hasQuestion = input(false);
  readonly questionRequest = input(0);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  constructor() {
    effect(() => { if (this.vm().focusRequest()) afterNextRender(() => this.focusComposer(), { injector: this.injector }); });
    effect(() => { if (this.questionRequest()) afterNextRender(() => this.question(true), { injector: this.injector }); });
  }
  question(focus = false): void {
    const question = this.host.nativeElement.querySelector<HTMLElement>('[chat-question]');
    if (question) { question.scrollIntoView({ block: 'nearest' }); if (focus) { question.tabIndex = -1; question.focus(); } }
  }
  focusComposer(): void { this.host.nativeElement.querySelector('tg-development-chat')?.dispatchEvent(new Event('focuscomposer')); }
}
