import { computed, signal } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { ProjectContentModel } from './project-content.model';
import { PluginContext } from '../../../shared/plugins/plugin.service.interface';

/** Host routing/lifetime only. Project metadata, navigation and sections belong to the plugin. */
export class ProjectContentViewModel {
  private readonly model = signal<ProjectContentModel>({ projectId: '', epoch: 0, managed: true });
  private readonly subscription;
  private disposed = false;
  readonly projectId = computed(() => this.model().projectId);
  readonly managed = computed(() => this.model().managed);
  readonly context = computed<PluginContext>(() => ({ projectId: this.model().projectId, epoch: this.model().epoch, active: true }));

  constructor(route: ActivatedRoute) {
    this.subscription = route.paramMap.subscribe(params => {
      if (this.disposed) return;
      const projectId = params.get('projectId') ?? '';
      if (projectId !== this.model().projectId)
        this.model.update(model => ({ projectId, epoch: model.epoch + 1, managed: true }));
    });
  }

  setManaged(managed: boolean): void {
    if (!this.disposed && managed !== this.model().managed) this.model.update(model => ({ ...model, managed }));
  }

  dispose(): void { this.disposed = true; this.subscription.unsubscribe(); }
}
