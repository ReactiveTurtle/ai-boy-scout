import { Component, DestroyRef, ElementRef, Injector, TemplateRef, afterNextRender, effect, inject, input } from '@angular/core';
import { SplitComponent, SplitAreaComponent } from 'angular-split';
import { NgTemplateOutlet } from '@angular/common';
import { ButtonComponent } from '../../core/components/button/button.component';
import { IconComponent } from '../../core/components/icon/icon.component';
import { GitDiffViewModel } from './entities/git-diff.view-model';
import { TaskDiffFileModel } from './entities/task-diff.model';

@Component({ selector: 'app-git-diff', imports: [ButtonComponent, IconComponent, NgTemplateOutlet, SplitComponent, SplitAreaComponent],
  templateUrl: './git-diff.components.html', styleUrl: './git-diff.components.scss' })
export class GitDiffComponent {
  readonly vm = input.required<GitDiffViewModel>();
  readonly changesVisible = input(true);
  readonly toolbarExtra = input<TemplateRef<unknown> | null>(null);
  readonly viewNavigation = input<TemplateRef<unknown> | null>(null);
  readonly fileDiscussion = input<TemplateRef<{ $implicit: TaskDiffFileModel }> | null>(null);
  readonly lineNumber = input<TemplateRef<{ file: TaskDiffFileModel; side: 'Old' | 'New'; number: number; text: string }> | null>(null);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  private readonly destroy = inject(DestroyRef);
  private observer: ResizeObserver | null = null;
  private page: HTMLElement | null = null;
  private readonly onPageScroll = () => {
    const frame = this.frame();
    if (!frame || !this.vm().layout.wide() || !frame.getClientRects().length || !this.page) return;
    const excess = this.page.getBoundingClientRect().top + 12 - frame.getBoundingClientRect().top;
    if (excess > 1) this.page.scrollTop = Math.max(0, this.page.scrollTop - excess);
  };
  constructor() {
    effect(() => {
      this.vm().loaded(); this.vm().cards().length;
      afterNextRender(() => this.observeLayout(), { injector: this.injector });
    });
    effect(() => {
      const request = this.vm().navigationRequest();
      if (request) afterNextRender(() => {
        this.host.nativeElement.querySelector<HTMLElement>(`article[data-file-id="${CSS.escape(request.id)}"]`)
          ?.scrollIntoView({ block: 'start', behavior: 'auto' });
      }, { injector: this.injector });
    });
    this.destroy.onDestroy(() => { this.observer?.disconnect(); this.page?.removeEventListener('scroll', this.onPageScroll); });
  }
  private frame(): HTMLElement | null { return this.host.nativeElement.querySelector('.workspace'); }
  private observeLayout(): void {
    const page = this.host.nativeElement.closest<HTMLElement>('.page-host');
    if (!page) return;
    if (this.page !== page) {
      this.page?.removeEventListener('scroll', this.onPageScroll); this.page = page;
      page.addEventListener('scroll', this.onPageScroll, { passive: true });
    }
    const measure = () => {
      if (!this.host.nativeElement.getClientRects().length) return;
      this.vm().layout.measure(this.host.nativeElement.clientWidth, page.clientHeight);
    };
    if (!this.observer) { this.observer = new ResizeObserver(measure); this.observer.observe(page); this.observer.observe(this.host.nativeElement); }
    measure();
  }
  scrollPanes(event: WheelEvent): void {
    if (event.ctrlKey || event.shiftKey || Math.abs(event.deltaX) > Math.abs(event.deltaY)) return;
    this.routeScroll(event, event.deltaY * (event.deltaMode === 1 ? 20 : event.deltaMode === 2 ? this.page?.clientHeight ?? 600 : 1));
  }
  pagePanes(event: KeyboardEvent): void {
    if (event.defaultPrevented || !['PageDown', 'PageUp'].includes(event.key) || (event.target as HTMLElement).closest('input,textarea,select,[contenteditable]')) return;
    this.routeScroll(event, (event.key === 'PageDown' ? 1 : -1) * (this.page?.clientHeight ?? 600));
  }
  private routeScroll(event: WheelEvent | KeyboardEvent, delta: number): void {
    const frame = this.frame();
    if (!this.page || !frame || !this.vm().layout.wide()) return;
    const distance = frame.getBoundingClientRect().top - (this.page.getBoundingClientRect().top + 12);
    if (delta > 0 && distance > 1) { event.preventDefault(); this.page.scrollTop += Math.min(delta, distance); return; }
    const pane = (event.target as HTMLElement).closest<HTMLElement>('.tree-pane,.diff-feed');
    if (delta < 0 && (!pane || pane.scrollTop <= 0)) { event.preventDefault(); this.page.scrollTop += delta; }
  }
}
