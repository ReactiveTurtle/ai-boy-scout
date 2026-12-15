import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const require = createRequire(import.meta.url), { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
const fixture = globalThis.tooltipFixture = { active: 0, cleanups: 0, positions: [], autoUpdate: null };
fixture.autoUpdate = (anchor, tip, update) => { fixture.active++; update(); let cleaned = false; return () => { if (!cleaned) { cleaned = true; fixture.active--; fixture.cleanups++; } }; };
const result = await build({ entryPoints: ['src/Plugins/UI/tooltip.mjs'], bundle: true, write: false, format: 'cjs', platform: 'node',
  plugins: [{ name: 'tooltip-lifecycle-fixture', setup(builder) {
    builder.onResolve({ filter: /^(?:lit|@floating-ui\/dom)$|\.scss$/ }, args => ({ path: args.path, namespace: 'fixture' }));
    builder.onLoad({ filter: /.*/, namespace: 'fixture' }, args => ({ contents: args.path.endsWith('.scss') ? `export default '';`
      : args.path === 'lit' ? `export class LitElement {constructor(){this.isConnected=true;this.updateComplete=Promise.resolve();}disconnectedCallback(){}} export const css=()=>'';export const unsafeCSS=x=>x;export const html=(parts,...values)=>parts.reduce((s,p,i)=>s+p+(values[i]??''),'');`
      : `export const autoUpdate=(...args)=>globalThis.tooltipFixture.autoUpdate(...args);export const computePosition=()=>new Promise(resolve=>globalThis.tooltipFixture.positions.push(resolve));export const offset=()=>({});export const flip=()=>({});export const shift=()=>({});` }));
  } }] });
const module = { exports: {} }; new Function('module', 'exports', result.outputFiles[0].text)(module, module.exports);
const exported = module.exports;
const registry = new Map(); globalThis.customElements = { get: key => registry.get(key), define: (key, value) => registry.set(key, value) };
exported.registerTooltip(); const original = registry.get('tg-tooltip'); exported.registerTooltip(); assert.equal(registry.get('tg-tooltip'), original);
const value = new exported.UiTooltip(); let open = false;
const tip = { style: {}, showPopover() { open = true; }, hidePopover() { open = false; }, matches() { return open; } };
value.renderRoot = { querySelector: key => key === '[popover]' ? tip : {} };
const tick = () => new Promise(resolve => setImmediate(resolve));
await value.show(); assert.equal(fixture.active, 0, 'Empty tooltip cannot start observers');
value.message = 'Owner supplied reason'; await value.show(); assert(open); assert.equal(fixture.active, 1);
fixture.positions.shift()({ x: 10, y: 20 }); await tick();
assert.deepEqual(tip.style, { visibility: 'visible', left: '10px', top: '20px' });
await value.show(); assert.equal(fixture.active, 1, 'Duplicate hover/focus must not create another subscription');
value.focused = true; value.scheduleClose(); assert.equal(value.closeTimer, null);
value.focused = false; value.scheduleClose(); assert(value.closeTimer); value.cancelClose(); assert.equal(value.closeTimer, null);
value.tipHovered = true; value.hide(); assert(!open); assert.equal(fixture.active, 0); assert(!value.tipHovered);
await value.show(); const late = fixture.positions.shift(); value.hide(); const before = { ...tip.style };
late({ x: 999, y: 999 }); await tick(); assert.deepEqual(tip.style, before, 'Closed tooltip must ignore a late async position');
await value.show(); fixture.positions.shift()({ x: 30, y: 40 }); await tick();
value.toggle({ newState: 'closed' }); assert.equal(fixture.active, 0, 'Native Escape/light-dismiss must release positioning');
open = false; await value.show(); const removed = fixture.positions.shift(); value.disconnectedCallback(); value.isConnected = false;
removed({ x: 777, y: 777 }); await tick(); assert.equal(fixture.active, 0); assert(!open); assert.notEqual(tip.style.left, '777px');
assert(value.render().includes('aria-describedby=tooltip-text') && value.render().includes('role="tooltip"'));
delete globalThis.tooltipFixture;
console.log('PASS actual tooltip class: opt-in idempotent registration, empty/duplicate open, focus/hover timer, native dismissal/unmount cleanup and late-position fence. Positioning/visual proof belongs to installed Chrome.');
