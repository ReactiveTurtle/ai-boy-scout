import { Component, computed, input } from '@angular/core';

export interface AgentActivityViewModel {
  chatUrl: string;
  state: 'loading' | 'available' | 'unavailable';
  entries: { text: string; truncated: boolean }[];
}

@Component({
  selector: 'app-agent-activity',
  templateUrl: './agent-activity.components.html',
  styleUrl: './agent-activity.components.scss',
})
export class AgentActivityComponent {
  readonly activity = input.required<AgentActivityViewModel>();
  readonly preview = computed(() => {
    const activity = this.activity();
    if (activity.state === 'loading') return 'Загружаем…';
    if (activity.state === 'unavailable') return 'OpenCode недоступен';
    const line = activity.entries.at(-1)?.text.replace(/\s+/g, ' ').trim() || 'Пока нет активности';
    return line.length > 140 ? line.slice(0, 137) + '…' : line;
  });
}
