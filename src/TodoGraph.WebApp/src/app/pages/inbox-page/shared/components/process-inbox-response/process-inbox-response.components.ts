import { Component, Input, OnChanges, inject } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { StageInteractionComponent } from '../../../../../shared/components/stage-interaction/stage-interaction.components';
import { MarkdownComponent } from '../../../../../shared/components/markdown/markdown.components';
import { OpenCodeInboxItemModel } from '../../../../../shared/models/todo-graph.models';
import { TODO_GRAPH_API } from '../../../../../shared/services/todo-graph-api.service.interface';
import { OPEN_CODE_INBOX } from '../../../../../shared/services/open-code-inbox.service.interface';
import { ProcessInboxResponseViewModel } from './entities/process-inbox-response.view-model';
import { AgentContextFormComponent } from '../../../../../shared/components/agent-context-form/agent-context-form.components';
import { INBOX_MOTION } from '../../services/inbox-motion.service.interface';

@Component({
  selector: 'app-process-inbox-response',
  imports: [ButtonComponent, StageInteractionComponent, MarkdownComponent, AgentContextFormComponent],
  templateUrl: './process-inbox-response.components.html',
  styleUrl: './process-inbox-response.components.scss',
})
export class ProcessInboxResponseComponent implements OnChanges {
  @Input({ required: true }) item!: OpenCodeInboxItemModel;
  readonly vm = new ProcessInboxResponseViewModel(inject(TODO_GRAPH_API), inject(OPEN_CODE_INBOX), inject(INBOX_MOTION));
  ngOnChanges(): void { void this.vm.load(this.item); }
}
