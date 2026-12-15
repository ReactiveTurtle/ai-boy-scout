import { fullLabelLines, GraphLabelFont, GraphLabelLayout } from './process-graph-route-labels';

// FontFaceSet belongs to the document: a worker canvas may silently substitute a
// different font. Measure actual SVG glyphs once per label/font, then send only
// the resulting plain geometry to the worker.
export class GraphLabelMeasurement {
  readonly font: GraphLabelFont;
  private readonly svg: SVGSVGElement;
  private readonly probes: SVGTextElement[];
  private readonly cache = new Map<string, GraphLabelLayout>();

  constructor(document: Document, style: CSSStyleDeclaration) {
    const ns = 'http://www.w3.org/2000/svg';
    this.svg = document.createElementNS(ns, 'svg');
    this.svg.setAttribute('aria-hidden', 'true');
    this.svg.style.cssText = 'position:fixed;width:1px;height:1px;visibility:hidden;pointer-events:none;overflow:hidden;contain:strict;';
    this.probes = ['400', '700'].map(weight => {
      const probe = document.createElementNS(ns, 'text');
      probe.style.font = `${weight} ${style.fontSize} ${style.fontFamily}`;
      probe.style.whiteSpace = 'pre'; probe.style.letterSpacing = style.letterSpacing; probe.style.wordSpacing = style.wordSpacing;
      probe.textContent = 'АБДЁÁgjW';
      this.svg.append(probe); return probe;
    });
    document.body.append(this.svg);
    const ascent = Math.max(...this.probes.map(probe => -probe.getBBox().y));
    const inkHeight = Math.max(...this.probes.map(probe => probe.getBBox().height));
    const size = Math.max(parseFloat(style.fontSize), Math.ceil(ascent));
    this.font = { font: `700 ${style.fontSize} ${style.fontFamily}`, size,
      lineHeight: Math.max(parseFloat(style.lineHeight) || size * 1.5, Math.ceil(inkHeight + 2)) };
  }

  layout(text: string): GraphLabelLayout {
    const cached = this.cache.get(text);
    if (cached) return cached;
    const lines = fullLabelLines(text, value => this.width(value));
    const layout = { lines, width: Math.ceil(Math.max(24, ...lines.map(line => this.width(line))) + 20),
      height: lines.length * this.font.lineHeight + 16 };
    this.cache.set(text, layout);
    return layout;
  }

  dispose(): void { this.svg.remove(); this.cache.clear(); }

  private width(text: string): number {
    return Math.max(...this.probes.map(probe => {
      probe.textContent = text;
      return Math.max(probe.getComputedTextLength(), probe.getBBox().width);
    }));
  }
}
