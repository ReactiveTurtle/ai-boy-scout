// Both editors are local anchored panels. Keep the full scrollable panel inside
// the viewport even when another toolbar contribution makes the action row lower.
export function fitEditor(widget) {
  const editor = widget.renderRoot.querySelector('.editor');
  if (!editor) return;
  if (matchMedia('(max-width:650px)').matches) { for (const name of ['position', 'top', 'right', 'max-height']) editor.style.removeProperty(name); return; }
  const trigger = widget.renderRoot.querySelector('.commit-panel > summary, .push-heading');
  if (!trigger) return;
  const margin = 16, desired = Math.min(560, innerHeight - margin * 2);
  const anchor = trigger.getBoundingClientRect(), width = editor.getBoundingClientRect().width;
  const top = Math.max(margin, Math.min(anchor.bottom + 8, innerHeight - desired - margin));
  editor.style.position = 'fixed';
  editor.style.top = `${top}px`;
  editor.style.right = `${Math.min(Math.max(margin, innerWidth - anchor.right), Math.max(margin, innerWidth - width - margin))}px`;
  editor.style.maxHeight = `${Math.max(0, innerHeight - top - margin)}px`;
}

export function watchEditor(widget) {
  const fit = () => fitEditor(widget);
  window.addEventListener('resize', fit);
  window.addEventListener('scroll', fit, true);
  return () => { window.removeEventListener('resize', fit); window.removeEventListener('scroll', fit, true); };
}
