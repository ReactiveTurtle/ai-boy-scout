import { Component, EventEmitter, Input, Output, input, output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ButtonComponent } from '../../../core/components/button/button.component';
import { MarkdownComponent } from '../markdown/markdown.components';
import { StageInteractionViewModel } from './stage-interaction.view-model';
import { AgentContextFormComponent } from '../agent-context-form/agent-context-form.components';
import { ProjectTaskImageViewModel } from '../../models/todo-graph.models';

@Component({ selector: 'app-stage-interaction', imports: [FormsModule, ButtonComponent, MarkdownComponent, AgentContextFormComponent],
  templateUrl: './stage-interaction.components.html', styleUrl: './stage-interaction.components.scss' })
export class StageInteractionComponent {
  @Input({ required: true }) interaction!: StageInteractionViewModel;
  @Input({ required: true }) busy = false;
  readonly files = input.required<readonly File[]>();
  readonly promptImages = input.required<ProjectTaskImageViewModel[]>();
  readonly filesChange = output<readonly File[]>();
  @Output() valueChange = new EventEmitter<{ id: string; value: string }>();
  @Output() action = new EventEmitter<string>();
}
