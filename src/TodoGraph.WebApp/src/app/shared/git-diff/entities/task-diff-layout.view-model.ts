import { computed, signal } from '@angular/core';

const key = 'todograph:diff-layout:v1';
const defaultRatio = 25;

export class TaskDiffLayoutViewModel {
  private readonly geometry = signal({ width: 0, height: 0 });
  private readonly preferredRatio = signal(this.restore());
  readonly wide = computed(() => this.geometry().width >= 760 && this.geometry().height >= 240);
  readonly height = computed(() => this.wide() ? Math.max(200, this.geometry().height - 24) : null);
  readonly minTree = computed(() => Math.max(15, 200 / Math.max(1, this.geometry().width - 12) * 100));
  readonly maxTree = computed(() => Math.min(60, 100 - 360 / Math.max(1, this.geometry().width - 12) * 100));
  readonly treeRatio = computed(() => Math.max(this.minTree(), Math.min(this.maxTree(), this.preferredRatio())));
  readonly codeRatio = computed(() => 100 - this.treeRatio());
  measure(width: number, height: number): void {
    if (this.geometry().width !== width || this.geometry().height !== height) this.geometry.set({ width, height });
  }
  resize(sizes: readonly (number | '*')[]): void {
    const ratio = sizes[0];
    if (typeof ratio !== 'number' || !Number.isFinite(ratio)) return;
    this.preferredRatio.set(Math.max(this.minTree(), Math.min(this.maxTree(), ratio)));
    try { localStorage.setItem(key, String(this.preferredRatio())); } catch { /* Viewing does not depend on preference storage. */ }
  }
  reset(): void { this.preferredRatio.set(defaultRatio); try { localStorage.removeItem(key); } catch { /* Best effort preference. */ } }
  private restore(): number {
    try {
      const raw = localStorage.getItem(key), value = raw === null ? defaultRatio : Number(raw);
      return Number.isFinite(value) && value >= 15 && value <= 60 ? value : defaultRatio;
    } catch { return defaultRatio; }
  }
}
