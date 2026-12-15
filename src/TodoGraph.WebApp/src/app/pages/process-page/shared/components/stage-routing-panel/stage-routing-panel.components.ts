import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { StageRoutingAction, StageRoutingPanelViewModel } from '../../../entities/stage-routing.model';

@Component({ selector: 'app-stage-routing-panel', imports: [FormsModule], changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './stage-routing-panel.components.html', styleUrl: './stage-routing-panel.components.scss' })
export class StageRoutingPanelComponent {
  readonly state = input.required<StageRoutingPanelViewModel>();
  readonly action = output<StageRoutingAction>();
}
