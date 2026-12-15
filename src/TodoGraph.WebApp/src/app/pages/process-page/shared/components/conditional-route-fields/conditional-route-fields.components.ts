import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { GraphConnectionDraft } from '../../../entities/process-graph-editor.model';

@Component({ selector: 'app-conditional-route-fields', imports: [FormsModule], changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './conditional-route-fields.components.html', styleUrl: './conditional-route-fields.components.scss' })
export class ConditionalRouteFieldsComponent {
  readonly value = input.required<Pick<GraphConnectionDraft, 'label' | 'targetId' | 'condition' | 'requiresApproval'>>();
  readonly targets = input.required<{ id: string; label: string }[]>();
  readonly change = output<Partial<GraphConnectionDraft>>();
}
