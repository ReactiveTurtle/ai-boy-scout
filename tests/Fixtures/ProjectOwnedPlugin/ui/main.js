// Owned fixture: real custom-element import and context, no simulated host slots.
class ProjectProof extends HTMLElement {
  set context(value) {
    this.textContent = `Плагин проекта: ${value.projectId}`;
    this.dataset.project = value.projectId;
  }
}
customElements.define('tg-project-proof', ProjectProof);
