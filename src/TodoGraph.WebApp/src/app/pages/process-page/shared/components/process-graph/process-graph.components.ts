import { ChangeDetectionStrategy, Component, ElementRef, OnChanges, OnDestroy, SimpleChanges, afterRenderEffect, computed, input, output, signal, untracked, viewChild } from '@angular/core';
import { ProcessGraphToolbarComponent } from '../process-graph-toolbar/process-graph-toolbar.components';
import { ProcessGraphLegendComponent } from '../process-graph-legend/process-graph-legend.components';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { GRAPH_NODE_WIDTH, GRAPH_NODE_HEIGHT, GraphPoint, ProcessGraphViewModel } from '../../../entities/process-graph.view-model';
import { GraphConnectionDraft, ProcessGraphEditorViewModel } from '../../../entities/process-graph-editor.model';
import { StageDraftModel } from '../../../entities/process.model';
import { StageRoutingAction } from '../../../entities/stage-routing.model';

@Component({
  selector: 'app-process-graph',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ProcessGraphToolbarComponent, ProcessGraphLegendComponent, IconComponent],
  host: { '[class.expanded]': 'expanded()', '(document:keydown.escape)': 'leaveGraph()', '(keydown.delete)': 'deleteSelectedEdge($event)' },
  templateUrl: './process-graph.components.html',
  styleUrl: './process-graph.components.scss',
})
export class ProcessGraphComponent implements OnChanges, OnDestroy {
  readonly processId = input.required<string>();
  readonly processName = input.required<string>();
  readonly expanded = input(false);
  readonly expandRequested = output<void>();
  readonly processRequested = output<void>();
  readonly editorCloseRequested = output<void>();
  readonly processSelected = output<string>();
  readonly processes = input<{ id: string; name: string }[]>([]);
  readonly busy = input(false);
  readonly routingPending = input(false);
  readonly dirty = input(false);
  readonly editorOpen = input(false);
  readonly editorKind = input('');
  readonly editorState = input<ProcessGraphEditorViewModel | null>(null);
  readonly stageChange = output<Partial<StageDraftModel>>();
  readonly stageModelChange = output<string>();
  readonly connectionChange = output<Partial<GraphConnectionDraft>>();
  readonly startStageRequested = output<void>();
  readonly detailsRequested = output<void>();
  readonly message = input<string | null>(null);
  readonly error = input<string | null>(null);
  readonly issues = input<{ stageId: string; message: string }[]>([]);
  readonly invalidStageIds = input<string[]>([]);
  readonly validateGraph = output<void>();
  readonly saveGraph = output<void>();
  readonly reloadGraph = output<void>();
  readonly edgeSelected = output<string>();
  readonly routingAction = output<StageRoutingAction>();
  readonly edgeDeletionRequested = output<void>();
  readonly connectionStarted = output<string>();
  readonly addStageRequested = output<void>();
  readonly addConnectionRequested = output<void>();
  readonly connectingSourceId = input('');
  readonly selectedEdgeId = input('');
  readonly focusRequest = input<{ id: string } | null>(null);
  readonly graph = input.required<ProcessGraphViewModel>();
  readonly selectedStageId = input('');
  readonly layoutError = input<string | null>(null);
  readonly stageSelected = output<string>();
  readonly editStageRequested = output<void>();
  readonly nodeMoved = output<{ id: string; point: GraphPoint }>();
  readonly moveFinished = output<void>();
  readonly resetLayout = output<void>();
  readonly compactLayout = output<void>();
  readonly scale = signal(1);
  readonly camera = signal<GraphPoint>({ x: 0, y: 0 });
  readonly panning = signal(false);
  readonly worldTransform = computed(() => `translate(${this.camera().x + this.graph().minX * this.scale()}px, ${this.camera().y + this.graph().minY * this.scale()}px) scale(${this.scale()})`);
  readonly viewBox = computed(() => `${this.graph().minX} ${this.graph().minY} ${this.graph().width} ${this.graph().height}`);
  readonly zoomLabel = computed(() => `${Math.round(this.scale() * 100)}%`);
  readonly stageCount = computed(() => this.graph().nodes.filter(node => !node.terminal).length);
  readonly feedbackTitle = computed(() => this.error()
    ? (this.issues().length ? `Незаполненных полей: ${this.issues().length} — подробнее` : 'Правки не применены — подробнее')
    : this.message()?.split('.')[0] ?? '');
  readonly viewportSize = signal({ width: 800, height: 600 });
  readonly renderEdges = computed(() => [...this.graph().edges.filter(edge => edge.id !== this.selectedEdgeId()),
    ...this.graph().edges.filter(edge => edge.id === this.selectedEdgeId())]);
  private readonly viewport = viewChild.required<ElementRef<HTMLElement>>('viewport');
  private drag: { id: string; pointerId: number; startX: number; startY: number; origin: GraphPoint; moved: boolean } | null = null;
  private suppressClick = false;
  private readonly pendingNodePositions = new Map<string, GraphPoint>();
  private pan: { pointerId: number; x: number; y: number; origin: GraphPoint } | null = null;
  private cameraFrame = 0;
  private pendingCamera: GraphPoint | null = null;
  private nodeFrame = 0;
  private pendingMove: { id: string; point: GraphPoint } | null = null;
  private fitPending = false;

  constructor() {
    afterRenderEffect(() => {
      const open = this.editorOpen(), stage = this.selectedStageId(), edge = this.selectedEdgeId();
      if (open && (stage || edge)) untracked(() => this.centerSelection());
    });
    afterRenderEffect(onCleanup => {
      const element = this.viewport().nativeElement;
      const measure = (): void => untracked(() => {
        this.viewportSize.set({ width: element.clientWidth, height: element.clientHeight });
        if (this.editorOpen()) this.centerSelection();
      });
      const observer = new ResizeObserver(measure);
      observer.observe(element); measure();
      onCleanup(() => observer.disconnect());
    });
    afterRenderEffect(() => {
      const request = this.focusRequest();
      if (request) untracked(() => {
        this.centerNode(request.id);
      });
    });
    afterRenderEffect(() => {
      if (!this.routingPending() && this.fitPending) untracked(() => { this.fitPending = false; this.fit(); });
    });
  }

  leaveGraph(): void { this.editorCloseRequested.emit(); }

  deleteSelectedEdge(event: Event): void {
    if (!(event instanceof KeyboardEvent)) return;
    if (this.busy() || !this.selectedEdgeId() || event.repeat || event.ctrlKey || event.altKey || event.metaKey || event.shiftKey) return;
    if ((event.target as Element).closest('input, textarea, select, [contenteditable]:not([contenteditable="false"]), [role="textbox"]')) return;
    event.preventDefault();
    this.edgeDeletionRequested.emit();
  }

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['graph']) this.pendingNodePositions.clear();
    if (changes['processId'] && !changes['processId'].firstChange) {
      this.flushCamera();
      this.scale.set(1);
      this.camera.set({ x: 0, y: 0 });
      this.drag = null;
    }
  }

  ngOnDestroy(): void { if (this.cameraFrame) cancelAnimationFrame(this.cameraFrame); if (this.nodeFrame) cancelAnimationFrame(this.nodeFrame); }

  zoom(factor: number): void {
    const viewport = this.viewport().nativeElement;
    this.zoomAround(factor, { x: viewport.clientWidth / 2, y: viewport.clientHeight / 2 });
  }
  fit(): void {
    if (this.routingPending()) { this.fitPending = true; return; }
    this.flushCamera();
    const viewport = this.viewport().nativeElement;
    const scale = Math.max(.02, Math.min(1, (viewport.clientWidth - 24) / this.graph().width, (viewport.clientHeight - 24) / this.graph().height));
    this.scale.set(scale);
    this.camera.set({ x: (viewport.clientWidth - this.graph().width * scale) / 2 - this.graph().minX * scale,
      y: (viewport.clientHeight - this.graph().height * scale) / 2 - this.graph().minY * scale });
  }
  reset(): void {
    this.flushCamera();
    this.pendingNodePositions.clear();
    this.resetLayout.emit();
    this.scale.set(1);
    this.camera.set({ x: 0, y: 0 });
  }

  compact(): void {
    this.flushCamera();
    this.pendingNodePositions.clear();
    this.compactLayout.emit();
    this.scale.set(1);
    this.camera.set({ x: 0, y: 0 });
  }

  centerNode(id: string): void {
    this.flushCamera();
    const node = this.graph().nodes.find(node => node.id === id);
    if (!node) return;
    const viewport = this.viewport().nativeElement;
    this.camera.set({ x: viewport.clientWidth / 2 - (node.x + GRAPH_NODE_WIDTH / 2) * this.scale(), y: viewport.clientHeight / 2 - (node.y + GRAPH_NODE_HEIGHT / 2) * this.scale() });
  }

  private centerSelection(): void {
    const edge = this.graph().edges.find(edge => edge.id === this.selectedEdgeId());
    if (!edge) { if (this.selectedStageId()) this.centerNode(this.selectedStageId()); return; }
    this.flushCamera(); const viewport = this.viewport().nativeElement;
    this.camera.set({ x: viewport.clientWidth / 2 - edge.labelX * this.scale(), y: viewport.clientHeight / 2 - edge.labelY * this.scale() });
  }

  panStart(event: PointerEvent): void {
    if (event.button !== 0 && event.button !== 1 || this.drag || this.pan) return;
    if ((event.target as Element).closest('.graph-feedback')) return;
    if (event.button === 0 && (event.target as Element).closest('.graph-node, .graph-edge, .graph-port')) return;
    event.preventDefault();
    this.flushCamera();
    this.pan = { pointerId: event.pointerId, x: event.clientX, y: event.clientY, origin: { ...this.camera() } };
    this.panning.set(true);
    this.viewport().nativeElement.setPointerCapture(event.pointerId);
  }

  panMove(event: PointerEvent): void {
    if (!this.pan || event.pointerId !== this.pan.pointerId) return;
    this.pendingCamera = { x: this.pan.origin.x + event.clientX - this.pan.x, y: this.pan.origin.y + event.clientY - this.pan.y };
    if (!this.cameraFrame) this.cameraFrame = requestAnimationFrame(() => { this.cameraFrame = 0; this.flushCamera(); });
  }

  panEnd(event: PointerEvent): void {
    if (event.pointerId !== this.pan?.pointerId) return;
    this.flushCamera();
    this.pan = null;
    this.panning.set(false);
  }

  wheel(event: WheelEvent): void {
    if ((event.target as Element).closest('.canvas-editor, .graph-feedback')) return;
    event.preventDefault();
    const element = this.viewport().nativeElement;
    const viewport = element.getBoundingClientRect();
    this.zoomAround(Math.exp(-event.deltaY * .002), { x: event.clientX - viewport.left - element.clientLeft, y: event.clientY - viewport.top - element.clientTop });
  }

  private zoomAround(factor: number, anchor: GraphPoint): void {
    this.flushCamera();
    const previous = this.scale();
    const next = Math.max(.02, Math.min(2, previous * factor));
    const ratio = next / previous;
    this.camera.update(point => ({ x: anchor.x - (anchor.x - point.x) * ratio, y: anchor.y - (anchor.y - point.y) * ratio }));
    this.scale.set(next);
  }

  private flushCamera(): void {
    if (this.cameraFrame) cancelAnimationFrame(this.cameraFrame);
    this.cameraFrame = 0;
    if (this.pendingCamera) { this.camera.set(this.pendingCamera); this.pendingCamera = null; }
  }

  pointerDown(event: PointerEvent, id: string, point: GraphPoint): void {
    if (event.button !== 0 || this.drag || this.connectingSourceId()) return;
    this.suppressClick = false;
    this.drag = { id, pointerId: event.pointerId, startX: event.clientX, startY: event.clientY, origin: { ...(this.pendingNodePositions.get(id) ?? point) }, moved: false };
    (event.currentTarget as HTMLElement).setPointerCapture(event.pointerId);
  }

  pointerMove(event: PointerEvent): void {
    const drag = this.drag;
    if (!drag || event.pointerId !== drag.pointerId) return;
    const dx = event.clientX - drag.startX;
    const dy = event.clientY - drag.startY;
    if (!drag.moved && Math.hypot(dx, dy) < 4) return;
    drag.moved = true;
    this.pendingMove = { id: drag.id, point: { x: drag.origin.x + dx / this.scale(), y: drag.origin.y + dy / this.scale() } };
    if (!this.nodeFrame) this.nodeFrame = requestAnimationFrame(() => { this.nodeFrame = 0; this.flushNode(); });
  }

  pointerEnd(event: PointerEvent): void {
    if (!this.drag || event.pointerId !== this.drag.pointerId) return;
    this.flushNode();
    this.suppressClick = this.drag.moved;
    if (this.drag.moved) this.moveFinished.emit();
    this.drag = null;
  }

  activate(id: string, terminal: boolean): void {
    if (this.suppressClick) { this.suppressClick = false; return; }
    const connecting = this.connectingSourceId();
    if (!terminal || connecting) {
      this.stageSelected.emit(id);
      if (!terminal && !connecting) {
        this.scale.set(Math.max(1, this.scale()));
        this.centerNode(id);
      }
    }
  }

  keyDown(event: KeyboardEvent, id: string, point: GraphPoint): void {
    const delta: Record<string, GraphPoint> = {
      ArrowLeft: { x: -1, y: 0 }, ArrowRight: { x: 1, y: 0 }, ArrowUp: { x: 0, y: -1 }, ArrowDown: { x: 0, y: 1 },
    };
    const direction = delta[event.key];
    if (!direction) return;
    event.preventDefault();
    const step = event.shiftKey ? 40 : 10;
    const origin = this.pendingNodePositions.get(id) ?? point;
    this.moveNode(id, { x: origin.x + direction.x * step, y: origin.y + direction.y * step });
    this.moveFinished.emit();
  }

  private moveNode(id: string, point: GraphPoint): void {
    const rounded = { x: Math.round(point.x), y: Math.round(point.y) };
    this.pendingNodePositions.set(id, rounded);
    this.nodeMoved.emit({ id, point: rounded });
  }

  private flushNode(): void {
    if (this.nodeFrame) cancelAnimationFrame(this.nodeFrame);
    this.nodeFrame = 0;
    const move = this.pendingMove; this.pendingMove = null;
    if (move) this.moveNode(move.id, move.point);
  }
}
