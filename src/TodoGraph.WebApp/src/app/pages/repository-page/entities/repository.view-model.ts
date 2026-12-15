import { computed, signal } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { TodoGraphApiServiceInterface } from '../../../shared/services/todo-graph-api.service.interface';
import { RepositoryPageModel } from './repository.model';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';

/** Host shell only. The repository's content/data/workers belong to discovered plugins. */
export class RepositoryViewModel {
  readonly projectId: string;
  private readonly model = signal<RepositoryPageModel>({ project: null, error: null });
  readonly project = computed(() => this.model().project);
  readonly error = computed(() => this.model().error);
  readonly notice = signal<string | null>(null);
  readonly managed = signal(true);
  readonly navigation = computed(() => ({ projectName: this.project()?.name ?? null }));
  readonly pluginContext = computed(() => ({ projectId: this.projectId, repositoryPath: this.project()?.fullPath, active: true, epoch: 0 }));
  private disposed = false;
  constructor(private readonly api: TodoGraphApiServiceInterface, route: ActivatedRoute) { this.projectId = route.snapshot.paramMap.get('projectId') ?? ''; }
  async load(): Promise<void> {
    this.model.update(model => ({ ...model, error: null }));
    try { const projects = await this.api.listProjects(); if (!this.disposed) { const project=projects.find(p => p.id === this.projectId) ?? null;this.model.set({ project, error: project?null:'Проект не найден. Вернитесь к списку проектов.' }); } }
    catch (error) { if (!this.disposed) this.model.update(model => ({ ...model,error:apiErrorMessage(error, 'Не удалось прочитать сведения о проекте. Содержимое плагинов загружается независимо.') })); }
  }
  async copyRepositoryPath(): Promise<void> { try { await navigator.clipboard.writeText(this.project()?.fullPath ?? ''); this.notice.set('Путь скопирован'); } catch { this.notice.set('Не удалось скопировать путь. Разрешите доступ к буферу обмена.'); } }
  dispose(): void { this.disposed = true; }
}
