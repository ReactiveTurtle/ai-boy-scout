import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { WorkshopIntegrationCardView } from '../../../entities/workshop-integration-card.view-model';

@Component({
  selector: 'app-workshop-integration',
  imports: [IconComponent],
  templateUrl: './workshop-integration.components.html',
  styleUrl: './workshop-integration.components.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class WorkshopIntegrationComponent {
  readonly vm = input.required<WorkshopIntegrationCardView>();
  readonly action = output<string>();
}
