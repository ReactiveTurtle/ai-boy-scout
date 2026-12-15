import { computed, signal } from '@angular/core';
import { ApplicationApiServiceInterface } from '../../../shared/services/application-api.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { ProjectApplicationModel } from './project-application.model';

export class ProjectApplicationViewModel {
  private readonly model = signal<ProjectApplicationModel>({ handles: [], loading: true, error: null });
  private disposed = false;
  readonly loading = computed(() => this.model().loading);
  readonly error = computed(() => this.model().error);
  readonly actions = computed(() => this.model().handles.map(handle => ({ name: handle.name,
    title: handle.name === 'launch' ? 'Запуск приложения' : handle.name, invokeUrl: handle.invokeUrl,
    summary: handle.profile.generationSummary ?? null, serviceCount: handle.profile.services.length,
    services: handle.profile.services.map(service => ({ ...service, portsLabel: service.ports.length
      ? `Фиксированные TCP-порты: ${service.ports.join(', ')}` : 'Фиксированные TCP-порты не указаны' })) })));
  constructor(private readonly api: ApplicationApiServiceInterface, private readonly projectId: string) {}
  async load(): Promise<void> {
    this.model.update(model => ({ ...model, loading: true, error: null }));
    try {
      const handles = await this.api.getHandles(this.projectId);
      if (!this.disposed) this.model.set({ handles, loading: false, error: null });
    } catch (error) {
      if (!this.disposed) this.model.update(model => ({ ...model, loading: false, error: apiErrorMessage(error, 'Не удалось прочитать действия проекта.') }));
    }
  }
  dispose(): void { this.disposed = true; }
}
