import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { MarkdownComponent } from '../../../../../shared/components/markdown/markdown.components';
import { ManualRouteChoice, ManualRouteViewModel } from '../../../entities/manual-route.model';

@Component({ selector: 'app-manual-route', imports: [FormsModule, ButtonComponent, MarkdownComponent],
  changeDetection: ChangeDetectionStrategy.OnPush, templateUrl: './manual-route.components.html', styleUrl: './manual-route.components.scss' })
export class ManualRouteComponent {
  readonly view = input.required<ManualRouteViewModel>();
  readonly busy = input(false);
  readonly valueChange = output<{ id: string; value: string }>();
  readonly choose = output<ManualRouteChoice>();
  readonly documents = output<void>();
}
