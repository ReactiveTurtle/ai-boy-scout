import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ArtifactRoleModel } from '../../models/todo-graph.models';

export const artifactRoleOptions: readonly { value: ArtifactRoleModel | null; label: string; description: string }[] = [
  { value: 'Reference', label: 'Эталон', description: 'Как должно быть: желаемый вид или поведение.' },
  { value: 'Result', label: 'Результат', description: 'Что получилось: фактический результат, не обязательно принятый.' },
  { value: 'Material', label: 'Материалы', description: 'Пояснения, доказательства, логи или пример ошибки.' },
  { value: null, label: 'Назначение не указано', description: 'Не считайте этот артефакт эталоном без явного назначения.' },
];

@Component({ selector: 'app-artifact-role', imports: [FormsModule], changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './artifact-role.components.html', styleUrl: './artifact-role.components.scss' })
export class ArtifactRoleComponent {
  readonly role = input<ArtifactRoleModel | null>(null);
  readonly readOnly = input(true);
  readonly busy = input(false);
  readonly changed = output<ArtifactRoleModel | null>();
  readonly options = artifactRoleOptions;
  label(): string { return this.options.find(option => option.value === this.role())!.label; }
  description(): string { return this.options.find(option => option.value === this.role())!.description; }
  choose(value: string): void {
    const option = this.options.find(item => (item.value ?? '') === value);
    if (option && option.value !== this.role()) this.changed.emit(option.value);
  }
}
