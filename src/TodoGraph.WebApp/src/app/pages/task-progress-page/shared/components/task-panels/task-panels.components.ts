import { Component, ElementRef, input, output, viewChildren } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { TaskPanel } from '../../../../../shared/models/project-navigation.models';
export type { TaskPanel } from '../../../../../shared/models/project-navigation.models';
@Component({ selector: 'app-task-panels', imports: [ButtonComponent], templateUrl: './task-panels.components.html', styleUrl: './task-panels.components.scss' })
export class TaskPanelsComponent {
  readonly active = input.required<TaskPanel>();
  readonly needsResponse = input(false);
  readonly diffNeedsAttention = input(false);
  readonly panelChange = output<TaskPanel>();
  readonly panels: { id: TaskPanel; label: string }[] = [
    { id: 'progress', label: 'Диалог' }, { id: 'task', label: 'Задача' },
    { id: 'diff', label: 'Diff' },
    { id: 'artifacts', label: 'Артефакты' }, { id: 'timeline', label: 'История' },
    { id: 'analysis', label: 'Анализ' }, { id: 'application', label: 'Приложение' },
  ];
  private readonly tabs = viewChildren<ButtonComponent, ElementRef<HTMLButtonElement>>('tab', { read: ElementRef });
  key(event: KeyboardEvent, index: number): void {
    const last = this.panels.length - 1;
    const next = event.key === 'ArrowRight' ? (index + 1) % this.panels.length
      : event.key === 'ArrowLeft' ? (index + last) % this.panels.length
      : event.key === 'Home' ? 0 : event.key === 'End' ? last : null;
    if (next === null) return;
    event.preventDefault();
    this.panelChange.emit(this.panels[next].id);
    this.tabs()[next].nativeElement.focus();
  }
}
