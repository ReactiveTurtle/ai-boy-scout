import { DOCUMENT } from '@angular/common';
import { DestroyRef, Injectable, inject, signal } from '@angular/core';
import { OpenCodeInboxItemModel } from '../models/todo-graph.models';
import { requiresInboxAttention } from '../utils/inbox-attention';
import { InboxSoundServiceInterface } from './inbox-sound.service.interface';

const preferenceKey = 'todograph:inbox-sound';

@Injectable({ providedIn: 'root' })
export class InboxSoundService implements InboxSoundServiceInterface {
  private readonly document = inject(DOCUMENT);
  private context: AudioContext | null = null;
  private readonly enabledState = signal(this.readPreference());
  private readonly readyState = signal(false);
  private readonly seen = new Set<string>();
  private initialized = false;
  readonly enabled = this.enabledState.asReadonly();
  readonly ready = this.readyState.asReadonly();

  constructor() {
    const unlock = () => { if (this.enabled()) void this.unlock(); };
    this.document.addEventListener('pointerdown', unlock, { passive: true });
    this.document.addEventListener('keydown', unlock);
    inject(DestroyRef).onDestroy(() => {
      this.document.removeEventListener('pointerdown', unlock);
      this.document.removeEventListener('keydown', unlock);
      void this.context?.close().catch(() => {});
    });
  }

  toggle(): void {
    this.enabledState.update(enabled => !enabled);
    try { globalThis.localStorage?.setItem(preferenceKey, String(this.enabled())); } catch { /* Session preference still works. */ }
    if (this.enabled()) void this.unlock();
  }

  observe(items: readonly OpenCodeInboxItemModel[]): void {
    const hasNew = items.some(item => !this.seen.has(item.id) && requiresInboxAttention(item));
    for (const item of items) this.seen.add(item.id);
    // A first snapshot is a baseline, not a burst of new notifications.
    if (this.initialized && hasNew && this.enabled()) this.play();
    this.initialized = true;
  }

  private async unlock(): Promise<void> {
    try {
      this.context ??= new AudioContext();
      this.context.onstatechange = () => this.readyState.set(this.context?.state === 'running');
      if (this.context.state === 'suspended') await this.context.resume();
      this.readyState.set(this.context.state === 'running');
    } catch { this.readyState.set(false); }
  }

  private play(): void {
    const context = this.context;
    if (!context || context.state !== 'running') return; // Never replay an old backlog after unlocking.
    try {
      for (const [frequency, delay] of [[660, 0], [880, 0.12]]) {
        const tone = context.createOscillator(), volume = context.createGain();
        const start = context.currentTime + delay;
        tone.type = 'sine';
        tone.frequency.value = frequency;
        volume.gain.setValueAtTime(0, start);
        volume.gain.linearRampToValueAtTime(0.07, start + 0.015);
        volume.gain.exponentialRampToValueAtTime(0.001, start + 0.22);
        tone.connect(volume).connect(context.destination);
        tone.onended = () => { tone.disconnect(); volume.disconnect(); };
        tone.start(start);
        tone.stop(start + 0.24);
      }
    } catch { this.readyState.set(false); }
  }

  private readPreference(): boolean {
    try { return globalThis.localStorage?.getItem(preferenceKey) !== 'false'; } catch { return true; }
  }
}
