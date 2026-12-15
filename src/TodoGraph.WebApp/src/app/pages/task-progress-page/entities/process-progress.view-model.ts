import type { ProcessRunModel } from '../../../shared/models/todo-graph.models';

export interface ProcessProgressStageViewModel {
  id: string;
  title: string;
  position: string;
  state: 'current' | 'visited' | 'pending';
  stateLabel: string;
  selected: boolean;
}

export interface ProcessProgressViewModel {
  heading: string;
  statusLabel: string;
  positionLabel: string;
  currentTitle: string;
  steps: { id: string; stage: ProcessProgressStageViewModel | null; label: string }[];
  neighbors: ProcessProgressStageViewModel[];
}

export function createProcessProgress(run: ProcessRunModel, statusLabel: string): ProcessProgressViewModel | null {
  if (!run.stages.length) return null;
  const activeIndex = run.stages.findIndex(stage => stage.stageId === run.currentStageId);
  const lastStageId = run.stageExecutions.at(-1)?.stageId;
  const lastIndex = run.stages.findIndex(stage => stage.stageId === lastStageId);
  const selectedIndex = activeIndex >= 0 ? activeIndex : lastIndex;
  if (selectedIndex < 0) return null;
  const visited = new Set(run.stageExecutions.map(execution => execution.stageId));
  const stages = run.stages.map<ProcessProgressStageViewModel>((stage, index) => {
    const state = index === activeIndex ? 'current' : visited.has(stage.stageId) ? 'visited' : 'pending';
    return { id: stage.stageId, title: stage.title, position: stage.position, state, selected: index === selectedIndex,
      stateLabel: state === 'current' ? statusLabel : state === 'visited' ? 'Есть выполнения' : 'Нет выполнений' };
  });
  const indices = new Set([0, stages.length - 1, selectedIndex]);
  for (let offset = 1; indices.size < Math.min(7, stages.length); offset++) {
    if (selectedIndex - offset >= 0) indices.add(selectedIndex - offset);
    if (indices.size < Math.min(7, stages.length) && selectedIndex + offset < stages.length) indices.add(selectedIndex + offset);
  }
  const selected = [...indices].sort((left, right) => left - right);
  const steps: ProcessProgressViewModel['steps'] = [];
  selected.forEach((index, ordinal) => {
    const previous = selected[ordinal - 1];
    if (ordinal > 0 && index - previous > 1) steps.push({ id: `gap-${index}`, stage: null, label: `Этапы ${previous + 2}–${index}` });
    const stage = stages[index];
    steps.push({ id: stage.id, stage, label: `${index + 1}. ${stage.title} — ${stage.stateLabel}` });
  });
  return { heading: activeIndex >= 0 ? 'Текущий этап' : 'Последний этап', statusLabel,
    positionLabel: `Этап ${selectedIndex + 1} из ${stages.length}`,
    currentTitle: `${stages[selectedIndex].position} ${stages[selectedIndex].title}`,
    steps, neighbors: stages.slice(Math.max(0, selectedIndex - 1), selectedIndex + 2) };
}
