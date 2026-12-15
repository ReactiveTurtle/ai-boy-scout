import { Component, input } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { MarkdownComponent } from '../../../../../shared/components/markdown/markdown.components';
import { AnalysisContent, TaskAnalysisViewModel } from '../../../entities/task-analysis.view-model';
import { AgentContextFormComponent } from '../../../../../shared/components/agent-context-form/agent-context-form.components';
import { TaskImageListComponent } from '../../../../../shared/components/task-image-list/task-image-list.component';

@Component({ selector: 'app-task-analysis', imports: [ButtonComponent, MarkdownComponent, AgentContextFormComponent, TaskImageListComponent],
  templateUrl: './task-analysis.components.html', styleUrl: './task-analysis.components.scss' })
export class TaskAnalysisComponent {
  readonly vm = input.required<TaskAnalysisViewModel>();
  navigate(event: KeyboardEvent, current: AnalysisContent): void {
    const tabs: AnalysisContent[] = this.vm().selected()?.cumulative ? ['notes', 'report', 'materials'] : ['report', 'materials'];
    const index = tabs.indexOf(current);
    const next = event.key === 'ArrowRight' ? (index + 1) % tabs.length : event.key === 'ArrowLeft' ? (index + tabs.length - 1) % tabs.length :
      event.key === 'Home' ? 0 : event.key === 'End' ? tabs.length - 1 : null;
    if (next === null) return;
    event.preventDefault(); this.vm().setContent(tabs[next]);
    const group = (event.currentTarget as HTMLElement).closest('[role="tablist"]');
    group?.querySelector<HTMLButtonElement>(`[data-content="${tabs[next]}"]`)?.focus();
  }
}
