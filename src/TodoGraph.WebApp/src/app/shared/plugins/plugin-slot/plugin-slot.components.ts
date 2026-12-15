import { AfterViewInit, Component, ElementRef, OnDestroy, effect, inject, input, output, untracked, viewChild } from '@angular/core';
import { PluginActivity, PluginContext, PluginTabStatus, PLUGINS } from '../plugin.service.interface';
import { PluginService } from '../plugin.service';
import { PluginSlotViewModel } from './entities/plugin-slot.view-model';
import { RouterLink } from '@angular/router';
import { remarkSourceSlot } from '../remarks/remark-source.interface';
import type { RemarkSourceElement, RemarkSourceMount } from '../remarks/remark-source.interface';
import { PluginNavigationRequest, readPluginNavigationIntent } from '../plugin-navigation';
const loads = new Map<string, Promise<void>>();
@Component({ selector: 'app-plugin-slot', imports: [RouterLink], providers: [{ provide: PLUGINS, useExisting: PluginService }], templateUrl: './plugin-slot.components.html', styleUrl: './plugin-slot.components.scss' })
export class PluginSlotComponent implements AfterViewInit, OnDestroy {
  readonly slot = input.required<string>(); readonly context = input.required<PluginContext>();
  readonly pluginId = input('');
  readonly element = input('');
  readonly changed = output<string>(); readonly ready = output<boolean>();
  readonly navigationRequested = output<PluginNavigationRequest>();
  readonly managed = output<boolean>();
  readonly activity = output<PluginActivity>();
  readonly tabstatus = output<PluginTabStatus>();
  readonly remarkssources = output<RemarkSourceMount[]>();
  readonly remarksactivity = output<{ id: string; status: PluginTabStatus }>();
  readonly remarksstate = output<{ ready: boolean; error: string | null }>();
  readonly vm = new PluginSlotViewModel(inject(PLUGINS));
  private readonly target = viewChild<ElementRef<HTMLElement>>('target');
  private readonly hostContent = viewChild<ElementRef<HTMLElement>>('hostContent');
  private projected: HTMLElement[] = [];
  private revision = 0; private disposed = false;
  private nodes = new Map<string, HTMLElement & { context?: PluginContext }>();
  private readonly nodeScopes = new WeakMap<HTMLElement, { projectId: string; directory?: string }>();
  private projectId: string | null = null;
  constructor() {
    effect(() => { this.vm.slot.set(this.slot()); this.vm.context.set(this.context()); this.vm.pluginId.set(this.pluginId()); this.vm.element.set(this.element()); });
    effect(() => { const id = this.context().projectId; if (id !== this.projectId) { this.projectId = id; this.vm.activate(id, !['worktree.tab', 'project.tab', 'project.content', 'worktree.panel', 'repository.content'].includes(this.slot())); } });
    effect(() => this.managed.emit(this.vm.managed()));
    effect(() => { this.vm.renderEpoch(); const contributions = this.vm.contributions(), context = this.vm.context(), target = this.target(); if (target) void this.render(contributions, context, target.nativeElement); });
    effect(() => { if (this.slot() === remarkSourceSlot) this.publishRemarksState(); });
  }
  ngAfterViewInit(): void { }
  private async render(items: ReturnType<PluginSlotViewModel['contributions']>, context: PluginContext, target: HTMLElement): Promise<void> {
    const revision = ++this.revision, holdImports = this.vm.holdImports();
    if (!holdImports) this.vm.error.set(null);
    const content = this.hostContent()?.nativeElement;
    if (!this.projected.length && content) this.projected = Array.from(content.children) as HTMLElement[];
    const expected = new Set(items.map(item => item.pluginId + ':' + item.element));
    for (const [key, node] of this.nodes) {
      const scope = this.nodeScopes.get(node);
      if (!expected.has(key) || holdImports && (scope?.projectId !== context.projectId || scope?.directory !== context.directory)) {
        this.restoreContent(node); node.remove(); this.nodes.delete(key);
      }
    }
    this.vm.hasMounted.set(this.nodes.size > 0);
    this.vm.importing.set(!holdImports && (this.vm.persistentSurface() ? items.some(item => !this.nodes.has(item.pluginId + ':' + item.element)) : items.length > 0));
    try {
      // Context/visibility changes reach already mounted elements immediately,
      // even while an import is pending. The revision below rejects late mounts.
      for (const node of this.nodes.values()) { node.context = context; this.nodeScopes.set(node, { projectId: context.projectId, directory: context.directory }); }
      if (holdImports) { this.ready.emit(this.nodes.size > 0); return; }
      this.ready.emit(false);
      if (this.slot() === remarkSourceSlot) this.publishRemarks(items);
      for (const item of items) {
        const url = new URL(item.entry, location.origin);
        const entryKey = url.href;
        if (this.vm.renderEpoch()) url.searchParams.set('retry', String(this.vm.renderEpoch()));
        if (url.origin !== location.origin || !url.pathname.startsWith(`/api/plugins/${item.pluginId}/assets/`)) throw new Error('Внешний код плагина не загружается.');
        let loading = loads.get(url.href);
        if (!loading) {
          loading = new Promise<void>((resolve, reject) => { const script = document.createElement('script'); script.type = 'module'; script.src = url.href; script.onload = () => resolve(); script.onerror = () => { script.remove(); loads.delete(url.href); reject(new Error('UI плагина ' + item.pluginId + ' не загрузился.')); }; document.head.append(script); });
          loads.set(url.href, loading);
        }
        await loading;
        // A successful cache-busted retry also satisfies later mounts of the
        // original entry. Re-executing it can define the same custom element twice.
        if (customElements.get(item.element)) loads.set(entryKey, loading);
        if (this.disposed || revision !== this.revision) return;
        if (this.vm.persistentSurface() && (this.vm.holdImports() || !this.vm.contributions().some(current => current.pluginId === item.pluginId && current.element === item.element && current.entry === item.entry))) return;
        if (!customElements.get(item.element)) throw new Error('Плагин не зарегистрировал ' + item.element);
        const key = item.pluginId + ':' + item.element;
        let node = this.nodes.get(key);
        if (!node) {
          node = document.createElement(item.element); node.dataset['pluginId'] = item.pluginId;
          node.addEventListener('pluginchange', event => this.changed.emit((event as CustomEvent<string>).detail));
          node.addEventListener('pluginnavigate', event => {
            const current = this.context(), scope = this.nodeScopes.get(node!);
            if (event.defaultPrevented || !event.cancelable || this.disposed || this.nodes.get(key) !== node || !node!.isConnected || !this.target()?.nativeElement.contains(node!) ||
              !this.vm.contributions().some(source => source.pluginId === item.pluginId && source.element === item.element && source.entry === item.entry) ||
              current.active === false || !current.projectId || scope?.projectId !== current.projectId || scope?.directory !== current.directory) return;
            const intent = readPluginNavigationIntent((event as CustomEvent<unknown>).detail); if (!intent) return;
            let accepted = false;
            this.navigationRequested.emit({ intent, scope: { projectId: current.projectId, directory: current.directory, epoch: current.epoch, active: current.active }, accept: () => { accepted = true; } });
            if (accepted) event.preventDefault();
          });
          node.addEventListener('pluginactivity', event => {
            const detail = (event as CustomEvent<PluginActivity>).detail;
            if (detail && typeof detail.action === 'string' && typeof detail.busy === 'boolean') this.activity.emit(detail);
          });
          node.addEventListener('plugintabstatus', event => {
            const detail = (event as CustomEvent<PluginTabStatus>).detail;
            if (detail && typeof detail.busy === 'boolean' && typeof detail.attention === 'boolean' &&
              (detail.count === undefined || Number.isSafeInteger(detail.count) && detail.count >= 0 && detail.count <= 9999)) {
              this.tabstatus.emit(detail);
              if (this.slot() === remarkSourceSlot) this.remarksactivity.emit({ id: key, status: detail });
            }
          });
          this.nodes.set(key, node); target.append(node);
          this.nodeScopes.set(node, { projectId: context.projectId, directory: context.directory });
          node.context = context;
        }
        if (item === items[0]) for (const child of this.projected) if (child.parentElement !== node) node.append(child);
      }
      if (this.slot() === remarkSourceSlot) this.publishRemarks(items);
      this.ready.emit(items.length > 0);
    } catch (error) { if (!this.disposed && revision === this.revision) { this.vm.error.set(error instanceof Error ? error.message : 'UI плагина недоступен.'); this.ready.emit(false); } }
    finally { if (!this.disposed && revision === this.revision) { this.vm.importing.set(false); this.vm.hasMounted.set(this.nodes.size > 0); } }
  }
  private publishRemarks(items: ReturnType<PluginSlotViewModel['contributions']>): void {
    // Output handlers and readiness reads must not become dependencies of the
    // render effect: render itself changes importing before/after each await.
    untracked(() => {
    this.remarkssources.emit(items.flatMap(item => {
      const id = item.pluginId + ':' + item.element, node = this.nodes.get(id);
      const context = this.context();
      return node && node.context?.projectId === context.projectId && node.context?.directory === context.directory && node.context?.epoch === context.epoch ? [{ id, label: item.title || item.pluginName, element: node as RemarkSourceElement }] : [];
    }));
    this.publishRemarksState();
    });
  }
  private publishRemarksState(): void { const error = this.vm.error() ?? this.vm.projectError(); this.remarksstate.emit({ ready: !this.vm.loading() && !this.vm.importing() && !error, error }); }
  private restoreContent(node: HTMLElement): void {
    const content = this.hostContent()?.nativeElement;
    if (content) for (const child of this.projected) if (child.parentElement === node) content.append(child);
  }
  ngOnDestroy(): void { this.disposed = true; this.revision++; for (const node of this.nodes.values()) { this.restoreContent(node); node.remove(); } this.nodes.clear(); }
}
