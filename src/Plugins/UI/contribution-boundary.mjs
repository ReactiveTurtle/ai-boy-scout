import { LitElement, html, css, unsafeCSS, nothing } from 'lit';
import { repeat } from 'lit/directives/repeat.js';
import baseStyles from './styles.scss';
import './alert.mjs';
import { uiButton } from './button.mjs';
import { contributionProblems } from './contribution-status.mjs';

/** Owner-rendered reporting boundary; no global DOM portal or plugin-specific knowledge. */
class ContributionBoundary extends LitElement {
  static properties = { projectId: { attribute: 'project-id' }, busyKey: { state: true }, diagnosticKey: { state: true } };
  static styles = [css`${unsafeCSS(baseStyles)}`, css`
    :host{display:block;min-width:0}.problem{margin-block:8px 12px}.problem-actions{display:flex;flex-wrap:wrap;gap:8px;margin-top:8px}
  `];
  constructor() {
    super(); this.sources = new Map(); this.busyKey = ''; this.diagnosticKey = ''; this.activeProblem = null;
    this.addEventListener('contributionstatus', event => {
      event.stopPropagation();
      const report = event.detail;
      report.owner = this;
      this.sources.set(report.source, report);
      this.requestUpdate();
    });
  }
  release(source) { if (this.sources.delete(source)) this.requestUpdate(); }
  disconnectedCallback() {
    super.disconnectedCallback();
    queueMicrotask(() => { if (!this.isConnected) { this.sources.clear(); this.activeProblem = null; } });
  }
  problems() {
    const problems = contributionProblems([...this.sources.values()].filter(source => source.source.context?.projectId === this.projectId));
    if (this.activeProblem && this.activeProject === this.projectId && !problems.some(problem => problem.key === this.activeProblem.key)) problems.push(this.activeProblem);
    return problems;
  }
  async retry(problem) {
    if (this.busyKey) return;
    this.busyKey = problem.key; this.activeProblem = problem; this.activeProject = this.projectId;
    try {
      // One local retry at a time; rows do not fan out into an unbounded burst.
      for (const source of problem.sources) {
        const current = this.sources.get(source.source);
        if (!this.isConnected || this.activeProject !== this.projectId || current?.controller !== source.controller || current.address !== source.address) continue;
        if (problem.pluginId ? !current.records.some(record => record.pluginId === problem.pluginId && record.error) : !current.discovery.error) continue;
        if (problem.pluginId) await source.controller.retry(problem.pluginId);
        else await source.controller.refresh();
        await source.waitForMounts(problem.pluginId);
      }
    } finally { this.busyKey = ''; this.activeProblem = null; }
  }
  render() {
    return html`${repeat(this.problems(), problem => problem.key, problem => html`<div class="problem" data-problem=${problem.key}>
      <tg-alert-v2 tone="warning" .heading=${problem.heading} .message=${problem.message}><span slot="action">${uiButton({ label: 'Повторить загрузку', icon: 'refresh', variant: 'outlined', color: 'gray', compact: true,
        busy: this.busyKey === problem.key, busyLabel: 'Загружаем…', disabled: !!this.busyKey,
        ariaLabel: `Повторить загрузку: ${problem.heading}`, onClick: () => void this.retry(problem) })}</span></tg-alert-v2>
      ${problem.updatedAt ? html`<p class="hint">Последняя успешная проверка: <time datetime=${problem.updatedAt}>${new Date(problem.updatedAt).toLocaleString('ru-RU')}</time></p>` : nothing}
      <div class="problem-actions">${uiButton({ label: this.diagnosticKey === problem.key ? 'Скрыть подробности' : 'Подробности ошибки', variant: 'outlined', color: 'gray', compact: true,
          onClick: () => { this.diagnosticKey = this.diagnosticKey === problem.key ? '' : problem.key; } })}</div>
      ${this.diagnosticKey === problem.key ? html`<pre class="hint">${[...problem.diagnostics].join('\n')}</pre>` : nothing}
    </div>`)}<slot></slot>`;
  }
}
if (!customElements.get('tg-contribution-boundary')) customElements.define('tg-contribution-boundary', ContributionBoundary);
