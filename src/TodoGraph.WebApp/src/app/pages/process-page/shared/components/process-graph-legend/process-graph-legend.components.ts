import { ChangeDetectionStrategy, Component } from '@angular/core';
import { IconComponent } from '../../../../../core/components/icon/icon.component';

@Component({
  selector: 'app-process-graph-legend', imports: [IconComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './process-graph-legend.components.html', styleUrl: './process-graph-legend.components.scss',
})
export class ProcessGraphLegendComponent {}
