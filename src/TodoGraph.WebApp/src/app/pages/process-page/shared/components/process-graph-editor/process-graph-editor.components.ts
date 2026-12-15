import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { ProcessGraphEditorViewModel, GraphConnectionDraft } from '../../../entities/process-graph-editor.model';
import { StageDraftModel } from '../../../entities/process.model';
import { StageBehaviorComponent } from '../stage-behavior/stage-behavior.components';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { StageRoutingAction } from '../../../entities/stage-routing.model';
import { StageRoutingPanelComponent } from '../stage-routing-panel/stage-routing-panel.components';

@Component({
  selector: 'app-process-graph-editor',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, ButtonComponent, StageBehaviorComponent, IconComponent, StageRoutingPanelComponent],
  templateUrl: './process-graph-editor.components.html',
  styleUrl: './process-graph-editor.components.scss',
})
export class ProcessGraphEditorComponent {
  readonly routingAction = output<StageRoutingAction>();
  readonly state = input.required<ProcessGraphEditorViewModel>();
  readonly closeEditor = output<void>();
  readonly stageChange = output<Partial<StageDraftModel>>();
  readonly stageModelChange = output<string>();
  readonly setStartStage = output<void>();
  readonly deleteStage = output<void>();
  readonly moveStage = output<-1 | 1>();
  readonly selectConnection = output<string>();
  readonly connectionChange = output<Partial<GraphConnectionDraft>>();
  readonly saveConnection = output<void>();
  readonly deleteConnection = output<void>();
}
