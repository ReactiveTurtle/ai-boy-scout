import { LitElement, css, unsafeCSS } from 'lit';
import { html, nothing, remarkSourceChanged } from '../../UI/sdk.mjs';
import { originalCommentCode } from './discussion-context.mjs';
import { oldestNotes } from './presentation-order.mjs';
import { displayState } from './discussion-status.mjs';
import { commentRelevance } from './comment-relevance.mjs';
import { renderRemarksSourceControls } from './remarks-source-controls.mjs';
import sourceStyles from './remarks-source.scss';

const keyOf = (item, discussion) => item.id + ':' + discussion.id;
const currentDiscussion = (view, key) => {
  for (const item of view.subscriptions ?? []) for (const discussion of item.snapshot?.discussions ?? []) if (keyOf(item, discussion) === key) return { item, discussion };
  return null;
};
function projectedRemark(view, item, discussion) {
  const root = oldestNotes(discussion.notes)[0]; if (!root) return [];
  const key = keyOf(item, discussion), mark = item.marks[discussion.id], state = displayState(mark);
  const latest = item.reviews?.filter(job => job.discussionId === discussion.id).at(-1);
  const relevance = commentRelevance(item, discussion);
  const source = originalCommentCode(item, discussion, root, { fullRange: true }), refresh = item.codeRefresh?.[discussion.id];
  let code = null;
  if (source?.lines) code = { state: 'ready', path: source.path, firstLine: source.lines[0].number, text: source.lines.map(line => line.text).join('\n') };
  else if (source) code = { state: ['Queued', 'Checking'].includes(refresh?.state) || view.codeContexts.pendingKeys.has(key) ? 'loading' : 'unavailable',
    message: refresh?.state === 'Error' ? refresh.error : source.warning };
  return [{ key, createdAt: root.createdAt, text: root.body, format: 'markdown', author: root.author,
    path: root.position?.new_path ?? root.position?.old_path ?? null,
    lineLabel: source?.start ? `L${source.start}${source.end !== source.start ? '–' + source.end : ''}` : null,
    closedLocally: state === 'Done', status: { label: `ИИ: ${relevance.label}`, tone: relevance.tone },
    externalStatus: discussion.resolved === true ? 'GitLab: закрыто' : discussion.resolved === false ? 'GitLab: открыто' : 'Комментарий GitLab', hasAnalysis: !!latest, code }];
}

export function registerRemarksSource(Comments) {
  class RemarkPanel extends LitElement {
    static properties = { source: { attribute: false }, remarkKey: { attribute: false }, kind: { attribute: false } };
    static styles = [...Comments.styles, css`${unsafeCSS(sourceStyles)}`];
    constructor() { super(); this.source = null; this.remarkKey = ''; this.kind = 'discussion'; }
    connectedCallback() { super.connectedCallback(); this.source?.remarkPanels.add(this); }
    disconnectedCallback() {
      const source = this.source; source?.remarkPanels.delete(this);
      // DOM reordering can detach/reconnect a stable card synchronously.
      // Release the controller only after an actual unmount, not a move.
      queueMicrotask(() => { if (!this.isConnected && this.source === source) this.source = null; });
      super.disconnectedCallback();
    }
    render() {
      const view = this.source; if (!view?.isConnected) return nothing;
      const addressed = currentDiscussion(view, this.remarkKey);
      if (!addressed) return html`<p class="attention" role="status">Обсуждение отсутствует в текущем снимке. Перечитайте источник GitLab; другой MR не подставляется.</p>`;
      const { item, discussion } = addressed, root = oldestNotes(discussion.notes)[0];
      if (this.kind === 'answer') return html`<div class="split-answer">${view.discussionActions(item, discussion, false, true, 'answer')}</div>`;
      if (this.kind === 'actions') return html`<div class="split-actions">${view.discussionActions(item, discussion, false, true, 'actions')}${view.notes(discussion, item, false, true)}<div class="toolbar"><a href=${`${item.url}#note_${root.id}`} target="_blank" rel="noopener noreferrer">Открыть обсуждение в GitLab</a>${view.deletion.menu(item, discussion, root, false)}</div></div>`;
      if (this.kind === 'discussion') return html`${view.discussionActions(item, discussion, false, true)}${view.notes(discussion, item, false, true)}<div class="toolbar"><a href=${`${item.url}#note_${root.id}`} target="_blank" rel="noopener noreferrer">Открыть обсуждение в GitLab</a>${view.deletion.menu(item, discussion, root, false)}</div>`;
      const snapshot = item.codeContexts?.[discussion.id]?.snapshot, error = view.codeContexts.errors.get(this.remarkKey), refresh = item.codeRefresh?.[discussion.id];
      return html`<section aria-label="Сохранённый контекст GitLab"><p class="hint">Это сохранённая исходная версия комментария, не текущий рабочий файл.</p>
        ${error || refresh?.state === 'Error' ? html`<p class="error" role="alert">${error ?? refresh.error}</p>` : nothing}
        <button @click=${() => view.codeContexts.check(item, discussion)} ?disabled=${view.codeContexts.pendingKeys.has(this.remarkKey) || view.loading || !view.fresh(item)}>Обновить исходные данные</button>
        ${snapshot?.anchors?.filter(anchor => anchor.noteIds?.includes(root.id)).map(anchor => html`<section><h4>Исходный код · ${anchor.side === 'Old' ? 'до изменений MR' : 'исходный результат MR'}</h4><p class="path">${anchor.commented.path} · ${anchor.commented.revision}</p>${anchor.commented.warning ? html`<p class="hint">${anchor.commented.warning}</p>` : nothing}${anchor.commented.excerpt !== null ? html`<pre>${anchor.commented.excerpt}</pre>` : html`<p class="hint">Исходный фрагмент не получен.</p>`}${anchor.originalDiff?.files?.map(file => html`<p class="path">${file.oldPath} → ${file.newPath}</p><pre>${file.diff}</pre>`)}</section>`) ?? html`<p class="hint">Сохранённый контекст ещё не получен. Нажмите «Обновить исходные данные».</p>`}
      </section>`;
    }
  }
  customElements.define('tg-gitlab-remark-panel', RemarkPanel);
  class RemarksSource extends Comments {
    static styles = [...Comments.styles, css`${unsafeCSS(sourceStyles)}`];
    static properties = { ...Comments.properties, sourceHistoryOpen: { state: true } };
    constructor() { super(); this.remarkPanels = new Set(); this.lastReadAt = null; this.sourceHistoryOpen = false; this.visibleRemarkCount = 50; this.projectionInput = null; this.orderedRemarks = []; }
    onWorktreeRead() { this.lastReadAt = new Date().toISOString(); }
    updated(changed) {
      if (changed.has('context')) this.statusSignature = null;
      if (changed.has('context') && this.scopeAddress !== this.address) {
        this.lastReadAt = null; this.sourceHistoryOpen = false; this.visibleRemarkCount = 50;
        for (const panel of [...this.remarkPanels]) panel.remove(); this.remarkPanels.clear();
      }
      super.updated(changed);
      if (changed.has('context') && this.worktree && (changed.get('context')?.epoch ?? 0) !== (this.context?.epoch ?? 0)) void this.load();
      for (const panel of this.remarkPanels) panel.requestUpdate();
      this.dispatchEvent(new Event(remarkSourceChanged));
    }
    readRemarks() {
      const loaded = !!this.worktree && !!this.lastReadAt;
      if (this.projectionInput !== this.subscriptions) {
        this.projectionInput = this.subscriptions;
        this.orderedRemarks = (this.subscriptions ?? []).flatMap(item => (item.snapshot?.discussions ?? []).map(discussion => ({ item, discussion,
          at: Date.parse(oldestNotes(discussion.notes)[0]?.createdAt ?? '') || 0, key: keyOf(item, discussion) })))
          .sort((left, right) => right.at - left.at || left.key.localeCompare(right.key));
      }
      return { scope: { projectId: this.projectId, directory: this.worktreeDirectory, epoch: this.context?.epoch ?? 0 },
        presentation: { kind: 'external', label: 'GitLab', icon: 'merge_type', tone: 'orange' },
        loaded, loading: this.loading || this.refreshing, error: this.stale ? this.error || 'Состояние GitLab не подтверждено.' : null,
        updatedAt: loaded ? this.lastReadAt : null, items: loaded ? this.orderedRemarks.slice(0, this.visibleRemarkCount).flatMap(({ item, discussion }) => projectedRemark(this, item, discussion)) : [],
        hasMore: loaded && this.orderedRemarks.length > this.visibleRemarkCount };
    }
    refreshRemarks() { return this.refreshProjection(); }
    loadMoreRemarks() { this.visibleRemarkCount += 50; this.requestUpdate(); }
    createRemarkPanel(key, kind) {
      if (!['discussion', 'context'].includes(kind)) throw new Error('Unsupported legacy remark panel');
      return this.makeRemarkPanel(key, kind);
    }
    createRemarkCardPanel(key, kind) {
      if (!['answer', 'actions'].includes(kind)) throw new Error('Unsupported card panel');
      return this.makeRemarkPanel(key, kind);
    }
    makeRemarkPanel(key, kind) {
      if (!currentDiscussion(this, key)) throw new Error('Remark is not current');
      const panel = document.createElement('tg-gitlab-remark-panel'); panel.source = this; panel.remarkKey = key; panel.kind = kind; return panel;
    }
    disconnectedCallback() {
      for (const panel of [...this.remarkPanels]) panel.remove(); this.remarkPanels.clear(); this.projectionInput = null; this.orderedRemarks = []; super.disconnectedCallback();
    }
    render() { return renderRemarksSourceControls(this); }
  }
  customElements.define('tg-gitlab-remarks-source', RemarksSource);
}
