import { DOCUMENT } from '@angular/common';
import { inject, Injectable, OnDestroy, signal } from '@angular/core';
import type { GraphRoutedEdge, ProcessGraphEdgeViewModel, ProcessGraphNodeViewModel } from '../../entities/process-graph.view-model';
import type { GraphRoutingJob, GraphRoutingSnapshot, GraphWorkerResponse } from '../../entities/process-graph-routing.messages';
import { GraphLabelFont, GraphLabelLayout } from '../../entities/process-graph-route-labels';
import { GraphLabelMeasurement } from '../../entities/process-graph-label-measurement';
import { previewGraphRoutes } from '../../entities/process-graph-route-preview';
import { ProcessGraphRoutingServiceInterface } from './process-graph-routing.service.interface';
import { automaticGraphSpacing, GraphSpacing } from '../../entities/process-graph-routing';

@Injectable()
export class ProcessGraphRoutingService implements ProcessGraphRoutingServiceInterface, OnDestroy {
  private readonly document = inject(DOCUMENT);
  private readonly snapshot = signal<GraphRoutingSnapshot | null>(null);
  readonly pending = signal(false);
  readonly error = signal<string | null>(null);
  private worker: Worker | null = null;
  private initialization: Promise<void> | null = null;
  private readyResolve: (() => void) | null = null;
  private readyReject: ((error: Error) => void) | null = null;
  private active: GraphRoutingJob | null = null;
  private queued: GraphRoutingJob | null = null;
  private wanted: GraphRoutingJob | null = null;
  private sequence = 0;
  private destroyed = false;
  private ready = false;
  private readonly visibleScopes = new Set<string>();
  private font!: GraphLabelFont;
  private measurement!: GraphLabelMeasurement;
  private readonly measurementVersion = signal(0);
  private fontStyleKey = '';
  private listening = false;
  private readonly fontLoaded = (): void => this.refreshMeasurement(true);
  private readonly resized = (): void => this.refreshMeasurement(false);
  private postedAt = 0;

  initialize(): Promise<void> {
    if (this.destroyed) return Promise.reject(new Error('Редактор графа закрыт.'));
    if (!this.initialization) this.error.set(null);
    this.initialization ??= new Promise<void>((resolve, reject) => {
      this.refreshMeasurement(true);
      if (!this.listening) {
        this.listening = true;
        this.document.fonts.addEventListener('loadingdone', this.fontLoaded);
        this.document.defaultView?.addEventListener('resize', this.resized);
      }
      this.readyResolve = resolve; this.readyReject = reject;
      this.worker = new Worker(new URL('../../entities/process-graph-routing.worker', import.meta.url), { type: 'module' });
      this.worker.onmessage = ({ data }: MessageEvent<GraphWorkerResponse>) => this.receive(data);
      this.worker.onerror = event => { event.preventDefault(); this.fail(event.message || 'Не удалось запустить расчёт связей.'); };
      this.worker.postMessage({ type: 'initialize' });
    }).catch(error => { this.initialization = null; this.worker?.terminate(); this.worker = null; throw error; });
    return this.initialization;
  }

  isReady(scope: string): boolean {
    const snapshot = this.snapshot();
    if (snapshot?.job.scope !== scope) return false;
    if (snapshot.job.key === this.wanted?.key) this.visibleScopes.add(scope);
    return this.visibleScopes.has(scope);
  }

  spacing(edges: ProcessGraphEdgeViewModel[], stageIds: string[], layout: 'compact' | 'horizontal'): GraphSpacing {
    this.measurementVersion();
    return automaticGraphSpacing(stageIds, edges, this.layouts(edges), layout);
  }

  route(nodes: ProcessGraphNodeViewModel[], edges: ProcessGraphEdgeViewModel[], scope: string): Map<string, GraphRoutedEdge> {
    this.measurementVersion();
    const snapshot = this.snapshot();
    const labels = this.layouts(edges);
    const key = this.jobKey(nodes, edges, scope);
    if (this.wanted?.key !== key) {
      const job: GraphRoutingJob = { type: 'route', id: ++this.sequence, key, scope, nodes: nodes.map(node => ({ ...node })),
        edges: edges.map(edge => ({ ...edge })), font: this.font, labels };
      this.wanted = job;
      // route() is consumed by a computed projection: publish status outside it.
      queueMicrotask(() => { if (!this.destroyed && this.wanted === job) this.enqueue(job); });
    }
    if (snapshot?.job.key === key) return snapshot.routes;
    return previewGraphRoutes(nodes, edges, snapshot?.job.scope === scope ? snapshot : null, this.font, labels);
  }

  async retry(): Promise<void> {
    this.worker?.terminate(); this.worker = null; this.ready = false; this.initialization = null; this.active = null; this.queued = null;
    this.error.set(null);
    await this.initialize();
    if (this.wanted) {
      this.wanted = { ...this.wanted, id: ++this.sequence, key: this.jobKey(this.wanted.nodes, this.wanted.edges, this.wanted.scope), font: this.font,
        labels: this.layouts(this.wanted.edges) };
      this.enqueue(this.wanted);
    }
  }

  ngOnDestroy(): void {
    this.destroyed = true; this.worker?.terminate(); this.worker = null;
    this.document.fonts.removeEventListener('loadingdone', this.fontLoaded);
    this.document.defaultView?.removeEventListener('resize', this.resized);
    this.measurement?.dispose();
    this.readyReject?.(new Error('Редактор графа закрыт.')); this.readyReject = null; this.readyResolve = null;
    this.active = null; this.queued = null; this.wanted = null; this.snapshot.set(null);
  }

  private enqueue(job: GraphRoutingJob): void {
    this.error.set(null);
    if (this.snapshot()?.job.key === job.key) { this.queued = null; this.pending.set(false); return; }
    this.pending.set(true);
    if (!this.ready) { this.queued = job; return; }
    if (this.active) { this.queued = this.active.key === job.key ? null : job; return; }
    this.queued = null;
    this.post(job);
  }

  private post(job: GraphRoutingJob): void { this.active = job; this.postedAt = performance.now(); this.worker!.postMessage(job); }

  private receive(message: GraphWorkerResponse): void {
    if (this.destroyed) return;
    if (message.type === 'ready') { this.ready = true; this.readyResolve?.(); this.readyResolve = null; this.readyReject = null; return; }
    if (message.type === 'error') { this.fail(message.message); return; }
    const job = this.active;
    if (!job || message.id !== job.id) return;
    this.active = null;
    if (job.scope === this.wanted?.scope && (this.snapshot()?.job.key !== this.wanted.key || job.key === this.wanted.key))
      this.snapshot.set({ job, routes: message.routes });
    performance.clearMeasures('todograph.graph.route');
    performance.measure('todograph.graph.route', { start: this.postedAt, end: performance.now(), detail: {
      ...message.detail, worker: true, computeDuration: message.duration,
    } });
    const next = this.queued ?? (this.snapshot()?.job.key !== this.wanted?.key && job.key !== this.wanted?.key ? this.wanted : null);
    this.queued = null;
    if (next && next.key !== job.key) this.post(next);
    else this.pending.set(false);
  }

  private fail(message: string): void {
    this.error.set(message); this.pending.set(false); this.active = null; this.queued = null;
    this.readyReject?.(new Error(message)); this.readyReject = null; this.readyResolve = null;
  }

  private jobKey(nodes: ProcessGraphNodeViewModel[], edges: ProcessGraphEdgeViewModel[], scope: string): string {
    return JSON.stringify([scope, this.font, nodes.map(node => [node.id, node.x, node.y]),
      edges.map(edge => [edge.id, edge.sourceId, edge.targetId, edge.label, this.measurement.layout(edge.label)])]);
  }

  private layouts(edges: ProcessGraphEdgeViewModel[]): Map<string, GraphLabelLayout> {
    return new Map(edges.map(edge => [edge.id, this.measurement.layout(edge.label)]));
  }

  private refreshMeasurement(force: boolean): void {
    if (this.destroyed) return;
    const style = getComputedStyle(this.document.querySelector('.graph-label-font-probe, .graph-edge text') ?? this.document.body);
    const key = [style.fontFamily, style.fontSize, style.lineHeight, style.letterSpacing, style.wordSpacing].join('|');
    if (!force && key === this.fontStyleKey) return;
    this.fontStyleKey = key;
    this.measurement?.dispose();
    this.measurement = new GraphLabelMeasurement(this.document, style);
    this.font = this.measurement.font;
    this.measurementVersion.update(value => value + 1);
  }
}
