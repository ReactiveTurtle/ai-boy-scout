import { ProcessModel } from '../../../shared/models/todo-graph.models';

// Graph editing is another author of the existing canonical Markdown format, not a separate definition store.
export function writeProcessSource(process: ProcessModel): string {
  const parts: string[] = [];
  const marker = (kind: string, metadata?: object): void => { parts.push(`<!-- todograph:${kind}${metadata ? ' ' + JSON.stringify(metadata) : ''} -->`); };
  const body = (text: string | null): void => { parts.push((text ?? '').trim(), ''); };
  marker('process', { model: process.openCodeModel, variant: process.openCodeVariant,
    ...(process.startStageId ? { startStageId: process.startStageId } : {}) });
  body(`# ${process.name}`);
  marker('prompt'); body(process.openCodePrompt);
  for (const block of [...process.blocks].sort((a, b) => a.position - b.position)) {
    marker('block', { id: block.id });
    for (const stage of [...block.stages].sort((a, b) => a.position - b.position)) {
      marker('stage', { id: stage.id, model: stage.openCodeModelOverride, variant: stage.openCodeVariantOverride,
        role: stage.role, backwardLink: stage.backwardLink, workflow: stage.workflow,
        ...(stage.rules.length ? { rules: stage.rules } : {}) });
      body(`### ${stage.title}`);
      if (stage.beforeInstructions) { marker('before'); body(stage.beforeInstructions); }
      marker('instructions'); body(stage.instructions);
      if (stage.afterInstructions) { marker('after'); body(stage.afterInstructions); }
      marker('criteria'); body(stage.completionCriteria);
    }
  }
  marker('end');
  return parts.join('\n') + '\n';
}
