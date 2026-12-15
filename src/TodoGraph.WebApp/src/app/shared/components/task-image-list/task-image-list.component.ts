import { ChangeDetectionStrategy, Component, input, output, signal } from '@angular/core';
import { ArtifactRoleModel, ProjectTaskImageViewModel } from '../../models/todo-graph.models';
import { ArtifactRoleComponent } from '../artifact-role/artifact-role.components';
import { ButtonComponent } from '../../../core/components/button/button.component';
import { ImageViewerComponent } from '../image-viewer/image-viewer.components';

@Component({
  selector: 'app-task-image-list',
  imports: [ButtonComponent, ImageViewerComponent, ArtifactRoleComponent],
  templateUrl: './task-image-list.component.html',
  styleUrl: './task-image-list.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    '[class.compact]': "size() === 'compact'",
    '[class.has-images]': 'images().length > 0',
  },
})
export class TaskImageListComponent {
  readonly images = input.required<readonly ProjectTaskImageViewModel[]>();
  readonly gallery = input<readonly ProjectTaskImageViewModel[]>([]);
  readonly size = input<'compact' | 'full'>('compact');
  readonly editRoles = input(false);
  readonly showRoles = input(true);
  readonly busy = input(false);
  readonly roleChange = output<{ imageId: string; role: ArtifactRoleModel | null }>();
  readonly openedId = signal<string | null>(null);
}
