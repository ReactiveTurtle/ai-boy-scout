import type { PluginContext } from '../plugin.service.interface';

/** Read projection only. The host assigns source identity from its contribution. */
export interface RemarkScope { projectId: string; directory: string; epoch: number; }
export type RemarkTone = 'neutral' | 'pending' | 'success' | 'error';
export type RemarkCode = { state: 'ready'; path: string; text: string; firstLine: number }
  | { state: 'loading' | 'unavailable'; message: string };
export interface SourceRemark {
  key: string;
  createdAt: string;
  text: string;
  format: 'plain' | 'markdown';
  author: string | null;
  path: string | null;
  lineLabel: string | null;
  closedLocally: boolean;
  status: { label: string; tone: RemarkTone };
  externalStatus: string | null;
  hasAnalysis: boolean;
  code: RemarkCode | null;
}
export interface RemarkSourceSnapshot {
  scope: RemarkScope;
  loaded: boolean;
  loading: boolean;
  error: string | null;
  /** Last successful source read, not the time of a rendering/status update. */
  updatedAt: string | null;
  items: readonly SourceRemark[];
  hasMore: boolean;
}
export type RemarkPanelKind = 'discussion' | 'context';
export type RemarkCardPanelKind = 'answer' | 'actions';
/** Existing source APIs own all writes, durable intents, permissions and recovery. */
export interface RemarkSourceElement extends HTMLElement {
  context?: PluginContext;
  readRemarks(): unknown;
  refreshRemarks(): void | Promise<void>;
  loadMoreRemarks?(): void | Promise<void>;
  createRemarkPanel(key: string, kind: RemarkPanelKind): HTMLElement;
  /** Optional split presentation; mounting must not start AI or write operations. */
  createRemarkCardPanel?(key: string, kind: RemarkCardPanelKind): HTMLElement;
}
export interface RemarkSourceMount { id: string; label: string; element: RemarkSourceElement; }

export const remarkSourceSlot = 'worktree.remarks';
export const remarkSourceChanged = 'pluginremarkschange';
