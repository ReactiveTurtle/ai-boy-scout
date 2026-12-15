import { computed, signal } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { PluginServiceInterface } from '../../../shared/plugins/plugin.service.interface';
import { PluginPageModel } from './plugin.model';
export class PluginPageViewModel {
  private readonly model = signal<PluginPageModel>({ id: '' });
  readonly id = computed(() => this.model().id); readonly context = signal({ projectId: '', application: true });
  readonly plugin = computed(() => this.service.catalog().plugins.find(plugin => plugin.id === this.id() && !plugin.ownerProjectId && plugin.contributions.some(ui => ui.slot === 'page')) ?? null);
  private readonly subscription;
  constructor(private readonly service: PluginServiceInterface, route: ActivatedRoute) { this.subscription = route.paramMap.subscribe(params => this.model.set({ id: params.get('pluginId') ?? '' })); void service.load(); }
  dispose(): void { this.subscription.unsubscribe(); }
}
