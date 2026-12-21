/**
 * Concept D — Production-Clean Application Shell Controller
 * Prototype-only controls live strictly inside a collapsed floating pill (never cluttering the header!).
 */
import { FACILITIES, NAV_GROUPS, INITIAL_INVENTORY, INITIAL_COUNTRIES, DASHBOARD_STATES, LOCATIONS } from './data.js';
import { icon, esc, badge, combobox, bindComboboxes, bindChartTooltips, openOverlay, toast } from './components.js';
import { renderLogin, renderDashboard, renderInventory, getFilteredInv, renderMaster, renderReceiving, renderAnalytics, renderTracking, renderComponents, renderPreview } from './screens.js';

const KEY = 'nexus3pl_p774_concept-d_v1';
const clone = (v) => JSON.parse(JSON.stringify(v));

function defaultState() {
  return {
    screen: 'dashboard',
    facilityId: 'FAC-KTM1',
    dashboardState: 'live',
    density: 'compact',
    sidebarCollapsed: false,
    openGroups: { overview: true, ops: true, outbound: false, analytics: true, master: false, system: false },
    showTargetLine: true,
    chartAsTable: false,
    inventory: clone(INITIAL_INVENTORY),
    invFilters: { q: '', status: 'ALL', client: 'ALL', sortBy: 'sku', sortDir: 'asc', page: 1, pageSize: 10 },
    invCols: { name: true, loc: true, lot: true, avail: true, alloc: true, quar: true, dmg: true },
    invSelected: [],
    colWidths: { sku: 165, name: 185 },
    countries: clone(INITIAL_COUNTRIES),
    masterSearch: '',
    masterStatus: 'ALL',
    receivingByFac: {
      'FAC-KTM1': clone(FACILITIES['FAC-KTM1'].receiving),
      'FAC-ORD1': clone(FACILITIES['FAC-ORD1'].receiving),
    },
    analyticsTab: 'overview',
    analyticsPeriod: '30d',
    trackingQuery: 'NX-2026-KTM-8841',
    trackingMode: 'valid',
    demoLoc: 'LOC-KTM-C1',
    demoClients: ['CLI-HSE'],
    inspectorOpen: false,
  };
}

let state;
try {
  const saved = localStorage.getItem(KEY);
  state = saved ? { ...defaultState(), ...JSON.parse(saved) } : defaultState();
} catch { state = defaultState(); }

const params = new URLSearchParams(window.location.search);
if (params.get('reset') === '1') state = defaultState();
if (params.get('screen')) state.screen = params.get('screen');
else if (window.location.hash.length > 1) state.screen = window.location.hash.slice(1);
if (params.get('state')) state.dashboardState = params.get('state');
if (params.get('facility') && FACILITIES[params.get('facility')]) state.facilityId = params.get('facility');

let mobileOpen = false;
let navFilter = '';
const root = document.getElementById('app');

function save() { try { localStorage.setItem(KEY, JSON.stringify(state)); } catch {} }
function setState(patch) {
  state = typeof patch === 'function' ? patch(state) : { ...state, ...patch };
  save();
  render();
}
function nav(route) {
  mobileOpen = false;
  window.history.replaceState(null, '', `#${route}`);
  setState({ screen: route });
  window.scrollTo({ top: 0 });
}

function crumbFor(s) {
  const map = { dashboard: 'Overview / Control Tower', inventory: 'Operations / Inventory Balances', receiving: 'Operations / Receiving', master: 'Master Data / Country Master', analytics: 'Analytics / Inventory & SLA', tracking: 'Outbound / Public Tracking', components: 'Design System / Showcase' };
  return map[s] || (s.startsWith('preview:') ? `Preview / ${s.slice(8)}` : 'Nexus3PL');
}

function renderSidebar() {
  const n = navFilter.trim().toLowerCase();
  return `<aside class="d-sidebar ${state.sidebarCollapsed ? 'is-collapsed' : ''} ${mobileOpen ? 'is-mobile-open' : ''}" aria-label="Primary navigation">
    <div class="d-sb-head">
      <a href="#dashboard" class="d-sb-brand" data-nav="dashboard">
        <img src="../assets/nexus-mark-light.svg" alt="Nexus3PL" width="28" height="28" />
        <span class="d-sb-btxt"><strong>Nexus3PL</strong><small>Enterprise WMS</small></span>
      </a>
      <button type="button" class="d-icon-btn d-sb-col-btn" id="d-sb-toggle" aria-label="${state.sidebarCollapsed ? 'Expand sidebar' : 'Collapse sidebar'}">${icon(state.sidebarCollapsed ? 'chevronRight' : 'chevronLeft', 15)}</button>
      <button type="button" class="d-icon-btn d-sb-mob-close" id="d-sb-close" aria-label="Close menu">${icon('close', 17)}</button>
    </div>
    <div class="d-sb-search-wrap">${icon('search', 13)}<input id="d-sb-search" class="d-sb-search" value="${esc(navFilter)}" placeholder="Filter menu…" aria-label="Filter navigation" /></div>
    <nav class="d-sb-nav">
      ${NAV_GROUPS.map((g) => {
        const items = g.items.filter((it) => !n || it.label.toLowerCase().includes(n));
        if (!items.length) return '';
        const open = n ? true : (state.openGroups[g.id] ?? g.defaultOpen);
        return `<div class="d-sb-grp">
          <button type="button" class="d-sb-grp-btn" data-grp="${g.id}" aria-expanded="${open}"><span>${esc(g.label)}</span>${icon(open ? 'chevronDown' : 'chevronRight', 12, 'd-sb-chev')}</button>
          <div ${open ? '' : 'hidden'}>${items.map((it) => {
            const act = state.screen === it.route;
            return `<a href="#${esc(it.route)}" class="d-sb-link ${act ? 'is-active' : ''}" data-nav="${esc(it.route)}" title="${esc(it.label)}" ${act ? 'aria-current="page"' : ''}>${icon(it.icon, 16)}<span class="d-sb-lbl">${esc(it.label)}</span></a>`;
          }).join('')}</div>
        </div>`;
      }).join('')}
    </nav>
    <div class="d-sb-foot">
      <div class="d-sb-user"><span class="d-avatar">OS</span><span class="d-sb-utxt"><strong>Ops Supervisor</strong><small>${esc(state.facilityId)}</small></span></div>
      <button type="button" class="d-sb-insp-link" id="d-insp-toggle" aria-expanded="${state.inspectorOpen}" title="Open Prototype Inspector (Alt+I)">${icon('sliders', 13)}<span class="d-sb-lbl">Prototype controls</span></button>
    </div>
  </aside>${mobileOpen ? '<div class="d-backdrop" id="d-mob-bd"></div>' : ''}`;
}

function renderInspector() {
  if (!state.inspectorOpen) return '';
  return `<div class="d-proto-panel" role="region" aria-label="Prototype controls">
    <div class="d-between" style="margin-bottom:8px"><strong style="font-size:12px">Prototype Inspector (Alt+I)</strong><button type="button" class="d-icon-btn d-btn-xs" id="d-insp-close" aria-label="Close prototype inspector">${icon('close', 14)}</button></div>
    <div class="d-field" style="margin-bottom:8px"><label>Dashboard evidence state</label>${combobox({ id: 'd-insp-state', label: 'Evidence state', value: state.dashboardState, options: DASHBOARD_STATES.map((s) => ({ value: s.id, label: s.label })), searchable: false })}</div>
    <div class="d-actions-row">
      <button type="button" class="d-btn d-btn-secondary d-btn-sm" id="d-insp-reset">${icon('refresh', 13)} Reset data</button>
      <a href="../index.html" class="d-btn d-btn-secondary d-btn-sm">Compare A/B/C/D</a>
    </div>
  </div>`;
}

function openCmd() {
  const all = NAV_GROUPS.flatMap((g) => g.items.map((it) => ({ ...it, grp: g.label })));
  openOverlay({
    title: 'Command palette',
    subtitle: 'Jump to any screen (Ctrl+K)',
    bodyHtml: `<div class="d-search-wrap" style="margin-bottom:10px">${icon('search', 14)}<input id="d-cmd-q" class="d-input" placeholder="Search screens…" aria-label="Search commands" /></div><div id="d-cmd-list" class="d-cmd-list"></div>`,
    onBind(panel, close) {
      const inp = panel.querySelector('#d-cmd-q');
      const lst = panel.querySelector('#d-cmd-list');
      const draw = (q = '') => {
        const n = q.toLowerCase();
        lst.innerHTML = all.filter((x) => !n || `${x.label} ${x.grp}`.toLowerCase().includes(n)).map((x) => `<button type="button" class="d-cmd-row" data-cr="${esc(x.route)}"><span class="d-actions-row">${icon(x.icon, 14)}<strong>${esc(x.label)}</strong></span><span class="d-muted">${esc(x.grp)}</span></button>`).join('');
      };
      draw('');
      inp.addEventListener('input', () => draw(inp.value));
      lst.addEventListener('click', (e) => { const b = e.target.closest('[data-cr]'); if (b) { close(); nav(b.dataset.cr); } });
    },
  });
}

function openCountryModal(mode, c = null) {
  const isRead = mode === 'view', isNew = mode === 'new';
  let dirty = false;
  openOverlay({
    title: isNew ? 'New country' : isRead ? `Inspect ${c.name}` : `Edit ${c.name}`,
    subtitle: isRead ? 'Read-only authoritative profile' : 'Prototype in-memory record',
    bodyHtml: `<form id="dm-form" class="d-grid-2" novalidate>
      <div class="d-field"><label for="dm-i2">ISO Alpha-2<span class="d-req">*</span></label><input id="dm-i2" class="d-input d-mono" maxlength="2" value="${esc(c?.iso2 || '')}" ${isRead || !isNew ? 'readonly' : ''} /><span class="d-err-txt" id="dm-e2" hidden></span></div>
      <div class="d-field"><label for="dm-i3">ISO Alpha-3<span class="d-req">*</span></label><input id="dm-i3" class="d-input d-mono" maxlength="3" value="${esc(c?.iso3 || '')}" ${isRead ? 'readonly' : ''} /><span class="d-err-txt" id="dm-e3" hidden></span></div>
      <div class="d-field"><label for="dm-nm">Country name<span class="d-req">*</span></label><input id="dm-nm" class="d-input" value="${esc(c?.name || '')}" ${isRead ? 'readonly' : ''} /><span class="d-err-txt" id="dm-en" hidden></span></div>
      <div class="d-field"><label for="dm-cr">Currency<span class="d-req">*</span></label><input id="dm-cr" class="d-input d-mono" maxlength="3" value="${esc(c?.currency || '')}" ${isRead ? 'readonly' : ''} /><span class="d-err-txt" id="dm-ec" hidden></span></div>
      <div class="d-field"><label for="dm-tz">Timezone</label><input id="dm-tz" class="d-input d-mono" value="${esc(c?.timezone || 'UTC')}" ${isRead ? 'readonly' : ''} /></div>
      <div class="d-field"><label for="dm-vt">Tax / VAT label</label><input id="dm-vt" class="d-input" value="${esc(c?.vatRate || '')}" ${isRead ? 'readonly' : ''} /></div>
    </form>`,
    footerHtml: isRead ? `<button type="button" class="d-btn d-btn-secondary" data-ov-close>Close</button>` : `<button type="button" class="d-btn d-btn-secondary" id="dm-can">Cancel</button><button type="button" class="d-btn d-btn-primary" id="dm-sav">Save</button>`,
    onBind(panel, close) {
      if (isRead) return;
      panel.querySelector('#dm-form').addEventListener('input', () => { dirty = true; });
      panel.querySelector('#dm-can').addEventListener('click', () => { if (!dirty || confirm('Discard unsaved changes?')) close(); });
      panel.querySelector('#dm-sav').addEventListener('click', () => {
        const i2 = panel.querySelector('#dm-i2').value.trim().toUpperCase();
        const i3 = panel.querySelector('#dm-i3').value.trim().toUpperCase();
        const nm = panel.querySelector('#dm-nm').value.trim();
        const cr = panel.querySelector('#dm-cr').value.trim().toUpperCase();
        const tz = panel.querySelector('#dm-tz').value.trim() || 'UTC';
        const vt = panel.querySelector('#dm-vt').value.trim() || '—';
        const err = (eid, iid, msg) => { panel.querySelector(eid).textContent = msg; panel.querySelector(eid).hidden = !msg; panel.querySelector(iid).classList.toggle('is-invalid', Boolean(msg)); return !msg; };
        const ok = err('#dm-e2', '#dm-i2', /^[A-Z]{2}$/.test(i2) ? '' : '2 letters required') & err('#dm-e3', '#dm-i3', /^[A-Z]{3}$/.test(i3) ? '' : '3 letters required') & err('#dm-en', '#dm-nm', nm.length >= 2 ? '' : 'Name required') & err('#dm-ec', '#dm-cr', /^[A-Z]{3}$/.test(cr) ? '' : '3-letter ISO code');
        if (!ok) return;
        setState((s) => ({ ...s, countries: isNew ? [{ id: i2, iso2: i2, iso3: i3, name: nm, currency: cr, timezone: tz, calendar: 'Gregorian', vatRate: vt, status: 'Active' }, ...s.countries] : s.countries.map((x) => x.id === c.id ? { ...x, iso3: i3, name: nm, currency: cr, timezone: tz, vatRate: vt } : x) }));
        close(); toast(isNew ? `Added ${nm}` : `Updated ${nm}`);
      });
    },
  });
}

function render() {
  if (state.screen === 'login') {
    root.innerHTML = renderLogin() + renderInspector();
    bindAll();
    return;
  }

  const facOpts = Object.values(FACILITIES).map((f) => ({
    value: f.id, label: `${f.code} — ${f.name}`, meta: `${f.countryCode} · ${f.tzShort}`, sublabel: `${f.country} · ${f.timezone} · ${f.currency}`,
  }));

  let body = '';
  if (state.screen === 'dashboard') body = renderDashboard(state);
  else if (state.screen === 'inventory') body = renderInventory(state);
  else if (state.screen === 'master') body = renderMaster(state);
  else if (state.screen === 'receiving') body = renderReceiving(state);
  else if (state.screen === 'analytics') body = renderAnalytics(state);
  else if (state.screen === 'tracking') body = renderTracking(state);
  else if (state.screen === 'components') body = renderComponents(state);
  else if (state.screen.startsWith('preview:')) body = renderPreview(state.screen.slice(8));
  else body = renderDashboard(state);

  root.innerHTML = `<div class="d-shell ${state.sidebarCollapsed ? 'sb-col' : ''}">
    ${renderSidebar()}
    <div class="d-main-col">
      <header class="d-topbar">
        <div class="d-tb-left">
          <button type="button" class="d-icon-btn d-tb-menu" id="d-mob-open" aria-label="Open menu">${icon('menu', 18)}</button>
          <div class="d-fac-cb">${combobox({ id: 'd-hdr-fac', label: 'Active warehouse facility', value: state.facilityId, options: facOpts, iconName: 'building' })}</div>
          <span class="d-crumb-inline">${esc(crumbFor(state.screen))}</span>
        </div>
        <div class="d-tb-right">
          <button type="button" class="d-btn d-btn-secondary d-btn-sm d-cmd-btn" id="d-cmd-open" aria-label="Open command palette">${icon('search', 13)}<span class="d-cmd-lbl">Search…</span><kbd class="d-kbd">Ctrl K</kbd></button>
          <button type="button" class="d-icon-btn" id="d-notif-btn" aria-label="Notifications">${icon('bell', 16)}</button>
          <button type="button" class="d-icon-btn" id="d-acct-btn" aria-label="Account menu">${icon('logout', 16)}</button>
        </div>
      </header>
      <main class="d-content" id="d-content">${body}</main>
    </div>
  </div>${renderInspector()}`;

  bindAll();
}

function bindAll() {
  root.querySelectorAll('[data-nav]').forEach((el) => el.addEventListener('click', (e) => { e.preventDefault(); nav(el.dataset.nav); }));
  root.querySelectorAll('[data-grp]').forEach((b) => b.addEventListener('click', () => setState((s) => ({ ...s, openGroups: { ...s.openGroups, [b.dataset.grp]: !(s.openGroups[b.dataset.grp] ?? true) } }))));
  root.querySelector('#d-sb-toggle')?.addEventListener('click', () => setState((s) => ({ ...s, sidebarCollapsed: !s.sidebarCollapsed })));
  root.querySelector('#d-mob-open')?.addEventListener('click', () => { mobileOpen = true; render(); });
  root.querySelector('#d-sb-close')?.addEventListener('click', () => { mobileOpen = false; render(); });
  root.querySelector('#d-mob-bd')?.addEventListener('click', () => { mobileOpen = false; render(); });
  root.querySelector('#d-sb-search')?.addEventListener('input', (e) => { navFilter = e.target.value; const p = e.target.selectionStart; render(); const i = root.querySelector('#d-sb-search'); i?.focus(); i?.setSelectionRange(p, p); });
  root.querySelector('#d-cmd-open')?.addEventListener('click', openCmd);
  root.querySelector('#d-acct-btn')?.addEventListener('click', () => nav('login'));
  root.querySelector('#d-notif-btn')?.addEventListener('click', () => {
    const f = FACILITIES[state.facilityId];
    openOverlay({ title: `Notifications · ${f.code}`, variant: 'drawer', bodyHtml: f.exceptions.map((e) => `<div class="d-exc-item"><div class="d-exc-left">${badge(e.priority)}<div class="d-exc-title" style="margin-top:4px">${esc(e.target)}</div><div class="d-muted">${esc(e.meta)}</div></div></div>`).join(''), footerHtml: `<button type="button" class="d-btn d-btn-secondary" data-ov-close>Close</button>` });
  });
  root.querySelector('#d-insp-toggle')?.addEventListener('click', () => setState((s) => ({ ...s, inspectorOpen: !s.inspectorOpen })));
  root.querySelector('#d-insp-close')?.addEventListener('click', () => setState({ inspectorOpen: false }));
  root.querySelector('#d-insp-reset')?.addEventListener('click', () => { setState(defaultState()); toast('Prototype data reset'); });

  // Login
  root.querySelector('#dl-pw-eye')?.addEventListener('click', (e) => { const p = root.querySelector('#dl-pw'); const sh = p.type === 'password'; p.type = sh ? 'text' : 'password'; e.currentTarget.setAttribute('aria-label', sh ? 'Hide password' : 'Show password'); });
  root.querySelector('#d-login-form')?.addEventListener('submit', (e) => { e.preventDefault(); toast('Signed into Concept D prototype'); nav('dashboard'); });

  // Dashboard
  root.querySelectorAll('[data-dash-act]').forEach((b) => b.addEventListener('click', () => { if (b.dataset.dashAct === 'retry') setState({ dashboardState: 'live' }); else toast('Snapshot refreshed'); }));
  root.querySelector('#d-toggle-target')?.addEventListener('click', () => setState((s) => ({ ...s, showTargetLine: !s.showTargetLine })));
  root.querySelector('#d-toggle-chart-tbl')?.addEventListener('click', () => setState((s) => ({ ...s, chartAsTable: !s.chartAsTable })));
  root.querySelectorAll('[data-pipe-id]').forEach((b) => b.addEventListener('click', () => {
    const p = FACILITIES[state.facilityId].pipeline.find((x) => x.id === b.dataset.pipeId);
    if (!p) return;
    const ds = state.dashboardState;
    const isUnavail = ds === 'unavailable';
    const isZero = ds === 'zero';
    const isStale = ds === 'stale';
    const bodyHtml = isUnavail
      ? `<div class="d-form-stack"><div>${badge('No data', 'neutral')}</div><p class="d-muted">No projection snapshot is available for <strong>${esc(state.facilityId)}</strong>. Queue depth and wait times are suppressed instead of displaying stale or fabricated values.</p></div>`
      : isZero
        ? `<div class="d-form-stack"><div>${badge('Idle · Verified 0', 'neutral')}</div><div><strong>Queue depth:</strong> 0</div><div><strong>Average wait:</strong> 0m</div><p class="d-muted">Verified zero activity recorded for ${esc(p.stage)} in this period.</p></div>`
        : `<div class="d-form-stack"><div>${badge(isStale ? `${p.state} (Stale)` : p.state, isStale ? 'warning' : p.tone)}</div><div><strong>Queue depth:</strong> ${esc(p.queue)}</div><div><strong>Average wait:</strong> ${esc(p.wait)}</div><p class="d-muted">${esc(p.detail)}</p></div>`;
    openOverlay({ title: `${p.stage} Queue · ${state.facilityId}`, variant: 'drawer', bodyHtml, footerHtml: `<button type="button" class="d-btn d-btn-secondary" data-ov-close>Close</button>` });
  }));

  // Inventory
  const invS = root.querySelector('#d-inv-search');
  if (invS) invS.addEventListener('input', (e) => { const v = e.target.value, p = e.target.selectionStart; setState((s) => ({ ...s, invFilters: { ...s.invFilters, q: v, page: 1 } })); const n = root.querySelector('#d-inv-search'); n?.focus(); n?.setSelectionRange(p, p); });
  root.querySelectorAll('[data-set-density]').forEach((b) => b.addEventListener('click', () => setState({ density: b.dataset.setDensity })));
  root.querySelector('#d-inv-cols')?.addEventListener('click', () => {
    const lbls = { name: 'Product', loc: 'Location', lot: 'Lot / Expiry', avail: 'Available', alloc: 'Allocated', quar: 'Quarantine', dmg: 'Damaged' };
    openOverlay({ title: 'Columns', bodyHtml: Object.entries(lbls).map(([k, l]) => `<label class="d-check-line" style="padding:5px 0"><input type="checkbox" data-dcol="${k}" ${state.invCols[k] ? 'checked' : ''} /><span>${l}</span></label>`).join(''), footerHtml: `<button type="button" class="d-btn d-btn-primary" data-ov-close>Done</button>`, onBind(p) { p.querySelectorAll('[data-dcol]').forEach((chk) => chk.addEventListener('change', () => setState((s) => ({ ...s, invCols: { ...s.invCols, [chk.dataset.dcol]: chk.checked } })))); } });
  });
  root.querySelectorAll('[data-dsort]').forEach((b) => b.addEventListener('click', () => setState((s) => ({ ...s, invFilters: { ...s.invFilters, sortBy: b.dataset.dsort, sortDir: s.invFilters.sortBy === b.dataset.dsort && s.invFilters.sortDir === 'asc' ? 'desc' : 'asc' } }))));
  root.querySelectorAll('[data-clr-chip]').forEach((b) => b.addEventListener('click', () => setState((s) => ({ ...s, invFilters: { ...s.invFilters, [b.dataset.clrChip]: b.dataset.clrChip === 'q' ? '' : 'ALL', page: 1 } }))));
  root.querySelector('#d-inv-clr-all')?.addEventListener('click', () => setState((s) => ({ ...s, invFilters: { ...s.invFilters, q: '', status: 'ALL', client: 'ALL', page: 1 } })));
  root.querySelector('#d-inv-prev')?.addEventListener('click', () => setState((s) => ({ ...s, invFilters: { ...s.invFilters, page: Math.max(1, s.invFilters.page - 1) } })));
  root.querySelector('#d-inv-next')?.addEventListener('click', () => setState((s) => ({ ...s, invFilters: { ...s.invFilters, page: s.invFilters.page + 1 } })));
  root.querySelector('#d-sel-all')?.addEventListener('change', (e) => { const ids = getFilteredInv(state).slice((state.invFilters.page - 1) * state.invFilters.pageSize, state.invFilters.page * state.invFilters.pageSize).map((r) => r.id); setState({ invSelected: e.target.checked ? ids : [] }); });
  root.querySelectorAll('.d-row-chk').forEach((chk) => chk.addEventListener('change', () => setState((s) => ({ ...s, invSelected: chk.checked ? [...new Set([...s.invSelected, chk.dataset.id])] : s.invSelected.filter((x) => x !== chk.dataset.id) }))));
  root.querySelector('#d-bulk-clr')?.addEventListener('click', () => setState({ invSelected: [] }));
  root.querySelector('#d-bulk-count')?.addEventListener('click', () => { toast(`Cycle count scheduled for ${state.invSelected.length} records`); setState({ invSelected: [] }); });
  root.querySelectorAll('[data-inv-view]').forEach((b) => b.addEventListener('click', () => {
    const r = state.inventory.find((x) => x.id === b.dataset.invView); if (!r) return;
    openOverlay({ title: r.sku, subtitle: r.name, variant: 'drawer', bodyHtml: `<div class="d-kv"><div><span class="d-muted">Status</span>${badge(r.status)}</div><div><span class="d-muted">Location</span><span class="d-mono">${esc(r.loc)}</span></div><div><span class="d-muted">Available</span><strong class="d-tabular">${r.avail} ${esc(r.uom)}</strong></div><div><span class="d-muted">Allocated</span><strong class="d-tabular">${r.alloc} ${esc(r.uom)}</strong></div><div><span class="d-muted">Quarantine</span><strong class="d-tabular">${r.quar}</strong></div><div><span class="d-muted">Damaged</span><strong class="d-tabular">${r.dmg}</strong></div><div><span class="d-muted">Unit Cost</span><strong class="d-tabular">${esc(r.currency)} ${r.unitCost}</strong></div><div><span class="d-muted">Last Move</span><span>${esc(r.lastMove)}</span></div></div>`, footerHtml: `<button type="button" class="d-btn d-btn-secondary" data-ov-close>Close</button>` });
  }));
  root.querySelectorAll('[data-inv-menu]').forEach((b) => b.addEventListener('click', () => toast(`Context actions opened for ${b.dataset.invMenu}`)));

  // Column drag-resize
  root.querySelectorAll('.d-resizer').forEach((rz) => {
    rz.addEventListener('mousedown', (e) => {
      e.preventDefault(); e.stopPropagation();
      const key = rz.dataset.resize, startX = e.clientX, startW = state.colWidths[key] || 185;
      const onMove = (me) => { state.colWidths[key] = Math.max(120, Math.min(420, startW + me.clientX - startX)); rz.parentElement.style.width = `${state.colWidths[key]}px`; rz.parentElement.style.minWidth = `${state.colWidths[key]}px`; };
      const onUp = () => { document.removeEventListener('mousemove', onMove); document.removeEventListener('mouseup', onUp); save(); };
      document.addEventListener('mousemove', onMove); document.addEventListener('mouseup', onUp);
    });
  });

  // Master Data
  const mq = root.querySelector('#d-mdm-q');
  if (mq) mq.addEventListener('input', (e) => { const v = e.target.value, p = e.target.selectionStart; setState({ masterSearch: v }); const n = root.querySelector('#d-mdm-q'); n?.focus(); n?.setSelectionRange(p, p); });
  root.querySelector('#d-mdm-new')?.addEventListener('click', () => openCountryModal('new'));
  root.querySelectorAll('[data-dm-view]').forEach((b) => b.addEventListener('click', () => openCountryModal('view', state.countries.find((x) => x.id === b.dataset.dmView))));
  root.querySelectorAll('[data-dm-edit]').forEach((b) => b.addEventListener('click', () => openCountryModal('edit', state.countries.find((x) => x.id === b.dataset.dmEdit))));
  root.querySelectorAll('[data-dm-deact]').forEach((b) => b.addEventListener('click', () => {
    const c = state.countries.find((x) => x.id === b.dataset.dmDeact); if (!c) return;
    openOverlay({ title: `Deactivate ${c.name}?`, bodyHtml: `<p>Mark <strong>${esc(c.name)}</strong> inactive in prototype memory.</p>`, footerHtml: `<button type="button" class="d-btn d-btn-secondary" data-ov-close>Cancel</button><button type="button" class="d-btn d-btn-danger" id="dm-dgo">Deactivate</button>`, onBind(p, cl) { p.querySelector('#dm-dgo').addEventListener('click', () => { setState((s) => ({ ...s, countries: s.countries.map((x) => x.id === c.id ? { ...x, status: 'Inactive' } : x) })); cl(); toast(`Deactivated ${c.name}`); }); } });
  }));

  // Receiving
  root.querySelector('#d-rcv-form')?.addEventListener('submit', (e) => {
    e.preventDefault();
    const inp = root.querySelector('#d-rcv-inp'), code = inp.value.trim();
    const rec = state.receivingByFac[state.facilityId];
    const m = rec.lines.find((l) => l.barcode === code || l.sku.toLowerCase() === code.toLowerCase());
    if (!m) { toast(`Barcode "${code || 'empty'}" not on ${rec.asnNumber}`, 'error'); inp.focus(); return; }
    setState((s) => ({ ...s, receivingByFac: { ...s.receivingByFac, [s.facilityId]: { ...rec, lines: rec.lines.map((l) => l.id === m.id ? { ...l, received: l.received + 1 } : l) } } }));
    toast(`+1 scanned · ${m.sku}`);
    root.querySelector('#d-rcv-inp')?.focus();
  });
  // Authoritative quantity binding for BOTH desktop and mobile/handheld receiving fields (P774A-R01)
  root.querySelectorAll('input[data-rl][data-f]').forEach((inp) => inp.addEventListener('change', () => {
    const lineId = inp.dataset.rl;
    const field = inp.dataset.f;
    const facId = state.facilityId;
    const nextVal = Math.max(0, Number(inp.value) || 0);
    const rec = state.receivingByFac[facId];
    if (!rec) return;
    const cur = rec.lines.find((l) => l.id === lineId);
    if (!cur || cur[field] === nextVal) return;
    state = {
      ...state,
      receivingByFac: {
        ...state.receivingByFac,
        [facId]: {
          ...rec,
          lines: rec.lines.map((l) => (l.id === lineId ? { ...l, [field]: nextVal } : l)),
        },
      },
    };
    save();
    // Defer DOM replacement past Chromium's native blur/change cycle to avoid innerHTML teardown errors
    queueMicrotask(() => render());
  }));
  root.querySelector('#d-rcv-confirm')?.addEventListener('click', () => {
    const rec = state.receivingByFac[state.facilityId];
    if (rec.lines.some((l) => l.received + l.damaged > l.expected)) { toast('Resolve over-received lines first', 'error'); return; }
    setState((s) => ({ ...s, receivingByFac: { ...s.receivingByFac, [s.facilityId]: { ...rec, status: 'Completed' } } }));
    toast('Receipt confirmed in prototype memory');
  });

  // Analytics & Tracking & Showcase
  root.querySelectorAll('[data-dat]').forEach((b) => b.addEventListener('click', () => setState({ analyticsTab: b.dataset.dat })));
  root.querySelectorAll('[data-tm]').forEach((b) => b.addEventListener('click', () => setState({ trackingMode: b.dataset.tm })));
  root.querySelector('#d-trk-form')?.addEventListener('submit', (e) => { e.preventDefault(); const q = root.querySelector('#d-trk-q').value.trim(); setState({ trackingQuery: q, trackingMode: q.toUpperCase() === 'NX-2026-KTM-8841' ? 'valid' : 'missing' }); });
  root.querySelector('#dc-modal')?.addEventListener('click', () => openCountryModal('new'));
  root.querySelector('#dc-drawer')?.addEventListener('click', () => openOverlay({ title: 'Detail Drawer', variant: 'drawer', bodyHtml: '<p class="d-muted">Slide-over enterprise detail panel with Escape dismissal and focus restoration.</p>', footerHtml: '<button type="button" class="d-btn d-btn-secondary" data-ov-close>Close</button>' }));
  root.querySelector('#dc-toast')?.addEventListener('click', () => toast('Prototype toast notification'));

  bindComboboxes(root, (id, val) => {
    if (id === 'd-hdr-fac') {
      const firstLoc = LOCATIONS.find((l) => l.facility === val)?.id || '';
      setState((s) => ({ ...s, facilityId: val, demoLoc: firstLoc, invSelected: [], invFilters: { ...s.invFilters, page: 1 } }));
    }
    else if (id === 'd-insp-state') setState({ dashboardState: val });
    else if (id === 'd-inv-client') setState((s) => ({ ...s, invFilters: { ...s.invFilters, client: val, page: 1 } }));
    else if (id === 'd-inv-status') setState((s) => ({ ...s, invFilters: { ...s.invFilters, status: val, page: 1 } }));
    else if (id === 'd-inv-psize') setState((s) => ({ ...s, invFilters: { ...s.invFilters, pageSize: Number(val), page: 1 } }));
    else if (id === 'd-mdm-st') setState({ masterStatus: val });
    else if (id === 'd-an-per') setState({ analyticsPeriod: val });
    else if (id === 'dc-loc') setState({ demoLoc: val });
    else if (id === 'dc-cli') setState({ demoClients: val });
  });
  bindChartTooltips(root);
}

window.addEventListener('keydown', (e) => {
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); if (state.screen !== 'login') openCmd(); }
  if (e.altKey && e.key.toLowerCase() === 'i') { e.preventDefault(); setState((s) => ({ ...s, inspectorOpen: !s.inspectorOpen })); }
});

render();
