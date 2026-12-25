/**
 * All 9 interactive screens for Nexus3PL Phase 7.7.4 prototypes.
 * Concept-specific structural composition differences apply directly in Dashboard & Shell.
 */
import {
  WAREHOUSES, CLIENTS, LOCATION_HIERARCHY, DASHBOARD_STATES,
  HOURLY_THROUGHPUT, ANALYTICS_CATEGORIES, TRACKING_SAMPLES,
} from './data.js';
import {
  icon, esc, renderBadge, renderCombobox,
  renderThroughputChart, renderCategoryChart,
} from './components.js';

function getFacility(id) {
  return WAREHOUSES.find((w) => w.id === id) || WAREHOUSES[0];
}
function getClient(id) {
  return CLIENTS.find((c) => c.id === id);
}

/* =========================== 1. LOGIN =========================== */
export function renderLoginScreen(state, concept) {
  const isDarkMark = concept === 'concept-b';
  const markSrc = isDarkMark ? '../assets/nexus-mark.svg' : '../assets/nexus-mark-light.svg';
  const conceptLabel = concept === 'concept-a' ? 'Concept A · Modern Enterprise' : concept === 'concept-b' ? 'Concept B · Premium Minimal' : 'Concept C · Operational Enterprise';
  return `
    <div class="login-shell">
      ${concept !== 'concept-b' ? `
        <aside class="login-brand-pane">
          <div class="login-brand-lockup">
            <img src="${markSrc}" alt="Nexus3PL logo" width="32" height="32" />
            <div>
              <strong>Nexus3PL</strong>
              <span>Warehouse & Logistics Platform</span>
            </div>
          </div>
          <div class="login-brand-copy">
            <h1>Operational control across every facility, tenant, and carrier.</h1>
            <p>Multi-country 3PL execution spanning inbound receiving, directed putaway, inventory balances, dispatch, and statutory billing.</p>
          </div>
          <div class="login-brand-meta">
            <span>NP · NPR · Bikram Sambat</span>
            <span>US · USD · Gregorian</span>
            <span>AE · AED · Regional DC</span>
          </div>
        </aside>
      ` : ''}
      <main class="login-form-pane">
        <div class="login-card">
          <div class="login-top">
            <div class="flex-row">
              <img src="../assets/nexus-mark.svg" alt="Nexus3PL" width="28" height="28" />
              <strong>Nexus3PL</strong>
            </div>
            ${renderBadge('Prototype', 'badge-info')}
          </div>
          <h1 class="login-title">Sign in to Operations Portal</h1>
          <p class="muted">${esc(conceptLabel)} — synthetic local authentication only.</p>

          <div id="login-alert-slot"></div>

          <form id="login-form" class="login-form" novalidate>
            <div class="nx-field">
              <label for="login-email">Work email<span class="nx-req">*</span></label>
              <input id="login-email" type="email" class="nx-input" value="ops.supervisor@nexus3pl.demo" autocomplete="username" placeholder="name@company.com" />
              <span class="nx-field-err" id="login-email-err" hidden></span>
            </div>
            <div class="nx-field">
              <label for="login-password">Password<span class="nx-req">*</span></label>
              <div class="pw-wrap">
                <input id="login-password" type="password" class="nx-input" value="demo-local-only" autocomplete="current-password" placeholder="Enter password" />
                <button type="button" class="nx-icon-btn pw-toggle" id="pw-toggle-btn" aria-label="Show password">${icon('eye', 16)}</button>
              </div>
              <span class="nx-field-err" id="login-pw-err" hidden></span>
            </div>
            <label class="login-remember">
              <input type="checkbox" id="login-remember" checked />
              <span>Remember this workstation for 8 hours</span>
            </label>
            <button type="submit" class="nx-btn nx-btn-primary login-submit" id="login-submit-btn">Sign in</button>
          </form>

          <div class="login-demo-row">
            <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" id="login-sim-invalid">Test invalid error</button>
            <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" id="login-sim-offline">Test API offline</button>
            <button type="button" class="nx-btn nx-btn-ghost nx-btn-sm" id="login-demo-enter">Enter workspace →</button>
          </div>
          <p class="login-foot muted">Prototype environment · No real credentials or backend calls. <a href="#tracking" class="nx-link">Public Shipment Tracking</a></p>
        </div>
      </main>
    </div>
  `;
}

/* =========================== 2. DASHBOARD =========================== */
export function renderDashboardScreen(state, concept) {
  const fac = getFacility(state.facilityId);
  const ds = state.dashboardState;

  const isUnavailable = ds === 'unavailable';
  const isStale = ds === 'stale';
  const isZero = ds === 'zero';
  const isPartial = ds === 'partial';
  const isRestricted = ds === 'restricted';
  const isLoading = ds === 'loading';
  const isError = ds === 'error';

  const val = (liveVal, zeroVal = '0', partialMissing = false) => {
    if (isUnavailable) return '—';
    if (isPartial && partialMissing) return 'Unavailable';
    if (isZero) return zeroVal;
    return liveVal;
  };

  const healthLabel = isUnavailable
    ? 'Health: Unavailable'
    : isZero
      ? 'Health: Idle (Verified 0)'
      : isPartial
        ? 'Health: Partial Evidence'
        : isStale
          ? 'Health: Stale (2h old)'
          : 'Health: 94 / 100';
  const healthBadgeVariant = isUnavailable ? 'badge-warning' : isStale ? 'badge-warning' : isPartial ? 'badge-info' : isZero ? 'badge-neutral' : 'badge-success';

  const stateSwitchHtml = `
    <div class="ds-state-bar">
      <span class="ds-state-label">Data state:</span>
      <div class="cb-inline-sm">
        ${renderCombobox({
          id: 'dash-state',
          label: 'Dashboard data state',
          value: ds,
          options: DASHBOARD_STATES.map((s) => ({ value: s.id, label: s.label })),
          searchable: false,
        })}
      </div>
    </div>
  `;

  let honestyBanner = '';
  if (isUnavailable) {
    honestyBanner = `<div class="nx-alert nx-alert-warning" role="status"><div><strong>Projections unavailable:</strong> Snapshot aggregation has not run for ${esc(fac.code)}. Metrics display <code>—</code> instead of misleading zeros, and Facility Health is marked <strong>Unavailable</strong>.</div><button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" data-dash-action="retry">Retry sync</button></div>`;
  } else if (isStale) {
    honestyBanner = `<div class="nx-alert nx-alert-warning" role="status"><div><strong>Stale snapshot:</strong> Last projection refreshed 2h 14m ago (${esc(fac.timezone)}). Treat operational queues as advisory until refreshed.</div><button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" data-dash-action="refresh">Refresh now</button></div>`;
  } else if (isPartial) {
    honestyBanner = `<div class="nx-alert nx-alert-info" role="status"><div><strong>Partial evidence:</strong> Inbound and picking snapshots are current; workforce and rack utilization projections are unavailable for this shift.</div></div>`;
  } else if (isRestricted) {
    honestyBanner = `<div class="nx-alert nx-alert-neutral" role="status"><div><strong>Restricted financial visibility:</strong> Labor cost and profitability metrics are redacted for this role scope. Operational throughput remains available.</div></div>`;
  } else if (isZero) {
    honestyBanner = `<div class="nx-alert nx-alert-neutral" role="status"><div><strong>Verified zero activity:</strong> Projection completed successfully with 0 movements recorded for the active window.</div></div>`;
  }

  if (isError) {
    return `
      <div class="screen-head">
        <div>
          <h1>Control Tower</h1>
          <p class="muted">${esc(fac.code)} · ${esc(fac.name)} · ${esc(fac.localDate)} ${esc(fac.localTime)}</p>
        </div>
        ${stateSwitchHtml}
      </div>
      <div class="nx-panel error-state-box" role="alert">
        ${icon('alert', 28)}
        <h2>Unable to load operational snapshot</h2>
        <p class="muted">The telemetry service did not respond in time. No cached business numbers were substituted with zero.</p>
        <button type="button" class="nx-btn nx-btn-primary" data-dash-action="retry">${icon('refresh', 14)} Retry snapshot</button>
      </div>
    `;
  }

  if (isLoading) {
    return `
      <div class="screen-head">
        <div><h1>Control Tower</h1><p class="muted">Refreshing facility telemetry…</p></div>
        ${stateSwitchHtml}
      </div>
      <div class="app-body-grid grid-4">
        ${[1, 2, 3, 4].map(() => `<div class="nx-panel"><div class="nx-skel" style="width:45%;margin-bottom:10px"></div><div class="nx-skel" style="width:65%;height:26px"></div></div>`).join('')}
      </div>
      <div class="nx-panel" style="margin-top:16px"><div class="nx-skel" style="width:30%;margin-bottom:14px"></div><div class="nx-skel" style="width:100%;height:170px"></div></div>
    `;
  }

  const kpis = [
    { label: 'Inbound received', value: val('486', '0'), unit: 'units', delta: isUnavailable || isZero ? 'No prior delta' : '+8.2% vs shift avg' },
    { label: 'Putaway completed', value: val('412', '0'), unit: 'lines', delta: isUnavailable || isZero ? '—' : '94% on-time SLA' },
    { label: 'Picking throughput', value: val('914', '0'), unit: 'units', delta: isUnavailable || isZero ? '—' : '112 UPH avg' },
    { label: 'Packed & manifested', value: val('835', '0'), unit: 'cartons', delta: isUnavailable || isZero ? '—' : '3 cutoffs left' },
    { label: 'Rack utilization', value: val('78.4%', '0%', true), unit: '', delta: isPartial || isUnavailable ? 'Snapshot missing' : '6.2% cold-chain' },
    { label: 'Cost-to-serve', value: isRestricted ? 'Restricted' : val(`${fac.currency} 18.4`, '—', true), unit: isRestricted ? '' : '/order', delta: isRestricted ? 'Role-redacted' : 'Advisory partition' },
  ];

  const exceptions = isZero ? [] : [
    { sev: 'danger', title: 'Quarantine hold — Insulin Glargine LOT-PHR-9942', meta: 'FAC-ORD1 · 12 packs awaiting QA release' },
    { sev: 'warning', title: 'Expiring lot inside 60 days — Vanilla Gelato 1L', meta: 'FAC-KTM1 · 420 EA · C1-A01-R02-L1-B01' },
    { sev: 'warning', title: 'Dock DOOR-02 ASN closeout pending', meta: 'ASN-2026-1220-014 · 1 line remaining (80 EA)' },
  ];

  const bottlenecks = [
    { stage: 'Receiving inflow', state: isUnavailable ? 'No snapshot' : isZero ? 'Idle' : 'Normal', queue: val('3 ASNs', '0') },
    { stage: 'Picking backlog', state: isUnavailable ? 'No snapshot' : isZero ? 'Idle' : 'Attention', queue: val('42 lines', '0') },
    { stage: 'Packing buffer', state: isUnavailable ? 'No snapshot' : isZero ? 'Idle' : 'Normal', queue: val('19 cartons', '0') },
    { stage: 'Dispatch staging', state: isUnavailable ? 'No snapshot' : isZero ? 'Idle' : 'Normal', queue: val('6 loads', '0') },
  ];

  const quickActions = `
    <div class="qa-bar">
      <button type="button" class="nx-btn nx-btn-primary nx-btn-sm" data-nav="receiving">${icon('inbound', 14)} Open receiving</button>
      <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" data-nav="inventory">${icon('boxes', 14)} Stock balances</button>
      <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" data-nav="master">${icon('plus', 14)} New master record</button>
      <button type="button" class="nx-btn nx-btn-ghost nx-btn-sm" data-dash-action="refresh">${icon('refresh', 14)} Sync now</button>
    </div>
  `;

  return `
    <div class="screen-head">
      <div>
        <div class="flex-row">
          <h1>Control Tower</h1>
          ${renderBadge(healthLabel, healthBadgeVariant)}
        </div>
        <p class="muted tabular-nums">${esc(fac.code)} · ${esc(fac.name)} · ${esc(fac.timezone)} · ${esc(fac.localDate)} ${esc(fac.localTime)} · Last synced 2m ago</p>
      </div>
      <div class="flex-row">
        ${stateSwitchHtml}
        <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" data-dash-action="refresh" aria-label="Refresh dashboard">${icon('refresh', 14)} Refresh</button>
      </div>
    </div>

    ${honestyBanner}

    <section class="kpi-strip kpi-strip-${concept}" aria-label="Key operational metrics">
      ${kpis.map((k) => `
        <div class="kpi-cell">
          <div class="kpi-label">${esc(k.label)}</div>
          <div class="kpi-val tabular-nums">${esc(k.value)}${k.unit ? ` <span class="kpi-unit">${esc(k.unit)}</span>` : ''}</div>
          <div class="kpi-meta">${esc(k.delta)}</div>
        </div>
      `).join('')}
    </section>

    ${concept === 'concept-c' ? `
      <div class="ops-split">
        <section class="nx-panel">
          <div class="panel-head"><h2>Exceptions requiring action</h2>${renderBadge(`${exceptions.length} open`, exceptions.length ? 'badge-warning' : 'badge-neutral')}</div>
          ${exceptions.length ? exceptions.map((ex) => `
            <div class="exc-row">
              ${renderBadge(ex.sev === 'danger' ? 'High' : 'Med', ex.sev === 'danger' ? 'badge-danger' : 'badge-warning')}
              <div class="exc-body"><strong>${esc(ex.title)}</strong><div class="muted">${esc(ex.meta)}</div></div>
              <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" data-nav="inventory">Inspect</button>
            </div>
          `).join('') : '<div class="empty-inline">No open exceptions for verified zero period.</div>'}
          <div class="panel-head" style="margin-top:14px"><h2>Quick actions</h2></div>
          ${quickActions}
        </section>
        <section class="nx-panel">
          <div class="panel-head"><h2>Hourly throughput</h2><span class="muted">Units / hour · ${esc(fac.timezone)}</span></div>
          ${renderThroughputChart(HOURLY_THROUGHPUT, { empty: isUnavailable, zero: isZero })}
        </section>
      </div>
      <section class="nx-panel">
        <div class="panel-head"><h2>Flow bottleneck diagnostics</h2></div>
        <div class="bn-grid">
          ${bottlenecks.map((b) => `<div class="bn-item"><span>${esc(b.stage)}</span><strong class="tabular-nums">${esc(b.queue)}</strong>${renderBadge(b.state, b.state === 'Attention' ? 'badge-warning' : b.state === 'No snapshot' ? 'badge-neutral' : 'badge-success')}</div>`).join('')}
        </div>
      </section>
    ` : `
      <div class="app-body-grid grid-2-1">
        <section class="nx-panel">
          <div class="panel-head">
            <div><h2>Hourly operational throughput</h2><p class="muted">Inbound, picking, and packed volume · ${esc(fac.localDate)}</p></div>
            ${renderBadge(fac.currency, 'badge-neutral')}
          </div>
          ${renderThroughputChart(HOURLY_THROUGHPUT, { empty: isUnavailable, zero: isZero })}
        </section>
        <section class="nx-panel">
          <div class="panel-head"><h2>Exceptions & SLA watch</h2>${renderBadge(`${exceptions.length} open`, exceptions.length ? 'badge-warning' : 'badge-neutral')}</div>
          <div class="exc-list">
            ${exceptions.length ? exceptions.map((ex) => `
              <div class="exc-row">
                ${renderBadge(ex.sev === 'danger' ? 'High' : 'SLA', ex.sev === 'danger' ? 'badge-danger' : 'badge-warning')}
                <div class="exc-body"><strong>${esc(ex.title)}</strong><div class="muted">${esc(ex.meta)}</div></div>
              </div>
            `).join('') : '<div class="empty-inline">No open SLA alerts in this verified zero snapshot.</div>'}
          </div>
          <div style="margin-top:14px">${quickActions}</div>
        </section>
      </div>
      <section class="nx-panel">
        <div class="panel-head"><h2>Flow velocity & bottleneck diagnostics</h2><span class="muted">${esc(fac.calendar)}</span></div>
        <div class="bn-grid">
          ${bottlenecks.map((b) => `<div class="bn-item"><span>${esc(b.stage)}</span><strong class="tabular-nums">${esc(b.queue)}</strong>${renderBadge(b.state, b.state === 'Attention' ? 'badge-warning' : b.state === 'No snapshot' ? 'badge-neutral' : 'badge-success')}</div>`).join('')}
        </div>
      </section>
    `}
  `;
}

/* =========================== 3. INVENTORY =========================== */
export function getFilteredInventory(state) {
  const f = state.invFilters;
  const q = f.q.trim().toLowerCase();
  let rows = state.inventory.filter((r) => {
    if (f.status !== 'ALL' && r.status !== f.status) return false;
    if (f.location !== 'ALL' && r.loc !== f.location) return false;
    if (state.clientId !== 'ALL' && r.clientId !== state.clientId) return false;
    if (q) {
      const cli = getClient(r.clientId)?.name || '';
      const hay = `${r.sku} ${r.name} ${r.barcode} ${r.lot} ${r.loc} ${cli}`.toLowerCase();
      if (!hay.includes(q)) return false;
    }
    return true;
  });

  rows = rows.slice().sort((a, b) => {
    const col = f.sortBy;
    let va = col === 'total' ? a.avail + a.alloc + a.quar + a.dmg : a[col];
    let vb = col === 'total' ? b.avail + b.alloc + b.quar + b.dmg : b[col];
    if (typeof va === 'number') return f.sortDir === 'asc' ? va - vb : vb - va;
    return f.sortDir === 'asc' ? String(va).localeCompare(String(vb)) : String(vb).localeCompare(String(va));
  });
  return rows;
}

export function renderInventoryScreen(state) {
  const f = state.invFilters;
  const cols = state.invCols;
  const filtered = getFilteredInventory(state);
  const totalPages = Math.max(1, Math.ceil(filtered.length / f.pageSize));
  const safePage = Math.min(Math.max(1, f.page), totalPages);
  const pageRows = filtered.slice((safePage - 1) * f.pageSize, safePage * f.pageSize);
  const sortArrow = (c) => (f.sortBy === c ? (f.sortDir === 'asc' ? ' ↑' : ' ↓') : '');

  const chips = [];
  if (f.q) chips.push({ key: 'q', label: `Search: ${f.q}` });
  if (f.status !== 'ALL') chips.push({ key: 'status', label: `Status: ${f.status}` });
  if (f.location !== 'ALL') chips.push({ key: 'location', label: `Location: ${f.location}` });
  if (state.clientId !== 'ALL') chips.push({ key: 'client', label: `Client: ${getClient(state.clientId)?.code || state.clientId}` });

  const statusOpts = ['ALL', 'Available', 'Low Stock', 'Expiring', 'Quarantine', 'Damaged', 'Out of Stock']
    .map((s) => ({ value: s, label: s === 'ALL' ? 'All statuses' : s }));
  const locOpts = [{ value: 'ALL', label: 'All locations' }, ...Array.from(new Set(state.inventory.map((r) => r.loc))).map((l) => ({ value: l, label: l }))];
  const clientOpts = [{ value: 'ALL', label: 'All clients' }, ...CLIENTS.map((c) => ({ value: c.id, label: c.name, sublabel: `${c.code} · ${c.country}` }))];

  return `
    <div class="screen-head">
      <div>
        <h1>Inventory balances</h1>
        <p class="muted tabular-nums">${filtered.length} matching SKU-lot records across authorized facilities · Right-aligned tabular quantities</p>
      </div>
      <div class="flex-row">
        <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" id="inv-density-toggle">${state.density === 'compact' ? 'Comfortable rows' : 'Compact rows'}</button>
        <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" id="inv-cols-btn">${icon('columns', 14)} Columns</button>
      </div>
    </div>

    <section class="nx-panel inv-toolbar-panel">
      <div class="inv-filters">
        <div class="nx-search-wrap inv-search">
          ${icon('search', 15)}
          <input type="text" class="nx-input" id="inv-search-input" value="${esc(f.q)}" placeholder="Search SKU, product name, barcode, or lot…" aria-label="Search inventory" />
        </div>
        ${renderCombobox({ id: 'inv-client', label: 'Filter by client', value: state.clientId, options: clientOpts, iconName: 'building' })}
        ${renderCombobox({ id: 'inv-status', label: 'Filter by stock status', value: f.status, options: statusOpts, searchable: false })}
        ${renderCombobox({ id: 'inv-location', label: 'Filter by location', value: f.location, options: locOpts, iconName: 'pin' })}
      </div>
      ${chips.length ? `
        <div class="filter-chips">
          ${chips.map((c) => `<button type="button" class="filter-chip" data-clear-chip="${c.key}">${esc(c.label)} ${icon('close', 12)}</button>`).join('')}
          <button type="button" class="nx-btn nx-btn-ghost nx-btn-sm" id="inv-clear-all">Clear all</button>
        </div>
      ` : ''}
      ${state.invSelected.length ? `
        <div class="bulk-bar">
          <strong>${state.invSelected.length} selected</strong>
          <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" id="inv-bulk-hold">Flag for cycle count</button>
          <button type="button" class="nx-btn nx-btn-ghost nx-btn-sm" id="inv-bulk-clear">Clear selection</button>
        </div>
      ` : ''}
    </section>

    <section class="nx-panel nx-table-panel density-${state.density}">
      <div class="scroll-cue">Scroll horizontally to inspect all quantity columns →</div>
      <div class="nx-table-scroll inv-desktop-table" tabindex="0" role="region" aria-label="Inventory balances table">
        <table class="nx-table">
          <thead>
            <tr>
              <th style="width:36px"><input type="checkbox" id="inv-select-all" aria-label="Select all visible rows" ${pageRows.length && pageRows.every((r) => state.invSelected.includes(r.id)) ? 'checked' : ''} /></th>
              ${cols.sku ? `<th><button type="button" class="sort-btn" data-sort="sku">SKU / Barcode${sortArrow('sku')}</button></th>` : ''}
              ${cols.name ? `<th><button type="button" class="sort-btn" data-sort="name">Product${sortArrow('name')}</button></th>` : ''}
              ${cols.loc ? `<th>Location</th>` : ''}
              ${cols.lot ? `<th>Lot / Expiry</th>` : ''}
              ${cols.avail ? `<th class="num"><button type="button" class="sort-btn" data-sort="avail">Available${sortArrow('avail')}</button></th>` : ''}
              ${cols.alloc ? `<th class="num">Allocated</th>` : ''}
              ${cols.quar ? `<th class="num">Quarantine</th>` : ''}
              ${cols.dmg ? `<th class="num">Damaged</th>` : ''}
              ${cols.total ? `<th class="num"><button type="button" class="sort-btn" data-sort="total">Total${sortArrow('total')}</button></th>` : ''}
              ${cols.status ? `<th>Status</th>` : ''}
              <th style="width:76px">Action</th>
            </tr>
          </thead>
          <tbody>
            ${pageRows.length ? pageRows.map((r) => {
              const total = r.avail + r.alloc + r.quar + r.dmg;
              const isSel = state.invSelected.includes(r.id);
              return `
                <tr class="${isSel ? 'is-selected' : ''}">
                  <td><input type="checkbox" class="inv-row-chk" data-id="${r.id}" aria-label="Select ${esc(r.sku)}" ${isSel ? 'checked' : ''} /></td>
                  ${cols.sku ? `<td><div class="cell-code mono" title="${esc(r.sku)}">${esc(r.sku)}</div><div class="muted mono">${esc(r.barcode)}</div></td>` : ''}
                  ${cols.name ? `<td><div class="cell-name" title="${esc(r.name)}">${esc(r.name)}</div><div class="muted">${esc(getClient(r.clientId)?.name || r.clientId)}</div></td>` : ''}
                  ${cols.loc ? `<td class="mono">${esc(r.loc)}</td>` : ''}
                  ${cols.lot ? `<td><div class="mono">${esc(r.lot)}</div><div class="muted tabular-nums">${esc(r.expiry)}</div></td>` : ''}
                  ${cols.avail ? `<td class="num">${r.avail.toLocaleString()}</td>` : ''}
                  ${cols.alloc ? `<td class="num">${r.alloc.toLocaleString()}</td>` : ''}
                  ${cols.quar ? `<td class="num">${r.quar ? `<span class="txt-danger">${r.quar}</span>` : '0'}</td>` : ''}
                  ${cols.dmg ? `<td class="num">${r.dmg || '0'}</td>` : ''}
                  ${cols.total ? `<td class="num"><strong>${total.toLocaleString()}</strong> <span class="muted">${esc(r.uom)}</span></td>` : ''}
                  ${cols.status ? `<td>${renderBadge(r.status)}</td>` : ''}
                  <td><button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" data-inv-inspect="${r.id}">Detail</button></td>
                </tr>
              `;
            }).join('') : `<tr><td colspan="12" class="empty-table">No inventory records match the active filters.</td></tr>`}
          </tbody>
        </table>
      </div>

      <div class="inv-mobile-cards">
        ${pageRows.map((r) => {
          const total = r.avail + r.alloc + r.quar + r.dmg;
          return `
            <div class="inv-m-card">
              <div class="flex-between"><span class="mono" style="font-weight:600;word-break:break-all">${esc(r.sku)}</span>${renderBadge(r.status)}</div>
              <div>${esc(r.name)}</div>
              <div class="inv-m-nums tabular-nums">
                <span>Avail: <strong>${r.avail}</strong></span>
                <span>Alloc: <strong>${r.alloc}</strong></span>
                <span>Total: <strong>${total} ${esc(r.uom)}</strong></span>
              </div>
              <div class="flex-between"><span class="muted mono">${esc(r.loc)}</span><button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" data-inv-inspect="${r.id}">Detail</button></div>
            </div>
          `;
        }).join('') || '<div class="empty-inline">No inventory records match.</div>'}
      </div>

      <div class="pagination-bar">
        <span class="muted tabular-nums">Showing ${filtered.length ? (safePage - 1) * f.pageSize + 1 : 0}–${Math.min(safePage * f.pageSize, filtered.length)} of ${filtered.length}</span>
        <div class="flex-row">
          <div style="width:110px">
            ${renderCombobox({ id: 'inv-pagesize', label: 'Rows per page', value: String(f.pageSize), options: ['10', '20', '36'].map((n) => ({ value: n, label: `${n} / page` })), searchable: false })}
          </div>
          <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" id="inv-prev" ${safePage <= 1 ? 'disabled' : ''}>Prev</button>
          <span class="muted tabular-nums">Page ${safePage} / ${totalPages}</span>
          <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" id="inv-next" ${safePage >= totalPages ? 'disabled' : ''}>Next</button>
        </div>
      </div>
    </section>
  `;
}

/* =========================== 4. MASTER DATA =========================== */
export function renderMasterScreen(state) {
  const q = state.masterSearch.trim().toLowerCase();
  const rows = state.countries.filter((c) => {
    if (state.masterStatus !== 'ALL' && c.status !== state.masterStatus) return false;
    if (q && !`${c.iso2} ${c.iso3} ${c.name} ${c.currency} ${c.timezone}`.toLowerCase().includes(q)) return false;
    return true;
  }).sort((a, b) => {
    const { col, dir } = state.masterSort;
    return dir === 'asc' ? String(a[col]).localeCompare(String(b[col])) : String(b[col]).localeCompare(String(a[col]));
  });

  return `
    <div class="screen-head">
      <div>
        <h1>Country & Currency Master</h1>
        <p class="muted">Authoritative jurisdictions, ISO-4217 currencies, IANA timezones, and statutory calendar rules (synthetic prototype data).</p>
      </div>
      <button type="button" class="nx-btn nx-btn-primary" id="mdm-new-btn">${icon('plus', 15)} New country</button>
    </div>

    <section class="nx-panel">
      <div class="mdm-toolbar">
        <div class="nx-search-wrap" style="flex:1;min-width:200px">
          ${icon('search', 15)}
          <input type="text" class="nx-input" id="mdm-search-input" value="${esc(state.masterSearch)}" placeholder="Search ISO code, country, currency, or timezone…" aria-label="Search countries" />
        </div>
        <div style="width:170px">
          ${renderCombobox({ id: 'mdm-status-filter', label: 'Filter by status', value: state.masterStatus, options: [{ value: 'ALL', label: 'All statuses' }, { value: 'Active', label: 'Active' }, { value: 'Inactive', label: 'Inactive' }], searchable: false })}
        </div>
      </div>

      <div class="nx-table-scroll" tabindex="0" role="region" aria-label="Country master table">
        <table class="nx-table">
          <thead>
            <tr>
              <th>ISO</th>
              <th>Country</th>
              <th>Currency</th>
              <th>Timezone</th>
              <th>Calendar</th>
              <th>Tax / VAT</th>
              <th>Status</th>
              <th>Actions</th>
            </tr>
          </thead>
          <tbody>
            ${rows.map((c) => `
              <tr>
                <td class="mono"><strong>${esc(c.iso2)}</strong> <span class="muted">${esc(c.iso3)}</span></td>
                <td><strong>${esc(c.name)}</strong></td>
                <td class="mono">${esc(c.currency)}</td>
                <td class="mono muted">${esc(c.timezone)}</td>
                <td>${esc(c.calendar)}</td>
                <td class="tabular-nums">${esc(c.vatRate)}</td>
                <td>${renderBadge(c.status)}</td>
                <td>
                  <div class="flex-row" style="flex-wrap:nowrap">
                    <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" data-mdm-view="${c.id}">View</button>
                    <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" data-mdm-edit="${c.id}">Edit</button>
                    ${c.status === 'Active' ? `<button type="button" class="nx-btn nx-btn-ghost nx-btn-sm" data-mdm-deact="${c.id}">Deactivate</button>` : ''}
                  </div>
                </td>
              </tr>
            `).join('') || '<tr><td colspan="8" class="empty-table">No countries match your filter.</td></tr>'}
          </tbody>
        </table>
      </div>
    </section>
  `;
}

/* =========================== 5. RECEIVING =========================== */
export function renderReceivingScreen(state) {
  const r = state.receiving;
  const totalExp = r.lines.reduce((s, l) => s + l.expected, 0);
  const totalRec = r.lines.reduce((s, l) => s + l.received, 0);
  const totalDmg = r.lines.reduce((s, l) => s + l.damaged, 0);
  const totalRem = Math.max(0, totalExp - totalRec - totalDmg);

  return `
    <div class="screen-head">
      <div>
        <div class="flex-row">
          <h1>Inbound & Receiving</h1>
          ${renderBadge(r.status)}
          ${renderBadge('Prototype simulation', 'badge-info')}
        </div>
        <p class="muted">${esc(r.asnNumber)} · ${esc(r.supplier)} · ${esc(r.dock)}</p>
      </div>
      <button type="button" class="nx-btn nx-btn-primary" id="rcv-confirm-btn">${icon('check', 15)} Confirm receipt</button>
    </div>

    <div class="rcv-summary-strip">
      <div><span>Expected</span><strong class="tabular-nums">${totalExp}</strong></div>
      <div><span>Received</span><strong class="tabular-nums">${totalRec}</strong></div>
      <div><span>Damaged</span><strong class="tabular-nums">${totalDmg}</strong></div>
      <div><span>Remaining</span><strong class="tabular-nums">${totalRem}</strong></div>
    </div>

    <section class="nx-panel">
      <form id="rcv-scan-form" class="rcv-scan-bar">
        <div class="nx-search-wrap" style="flex:1;min-width:200px">
          ${icon('barcode', 16)}
          <input type="text" class="nx-input mono" id="rcv-barcode-input" placeholder="Scan or type barcode (e.g. 8901234560067) and press Enter…" aria-label="Barcode scanner input" />
        </div>
        <button type="submit" class="nx-btn nx-btn-primary">Scan +1</button>
      </form>
      <p class="muted" style="margin-top:6px">Keyboard workflow: Focus remains on the barcode field after each scan. Try <code>8901234560067</code> or edit quantities directly below.</p>
    </section>

    <section class="nx-panel nx-table-panel">
      <div class="nx-table-scroll" tabindex="0" role="region" aria-label="Receiving ASN lines">
        <table class="nx-table">
          <thead>
            <tr>
              <th>Item / SKU</th>
              <th>Lot / Expiry</th>
              <th>Location</th>
              <th class="num">Expected</th>
              <th class="num">Received</th>
              <th class="num">Damaged</th>
              <th class="num">Remaining</th>
            </tr>
          </thead>
          <tbody>
            ${r.lines.map((l) => {
              const rem = l.expected - l.received - l.damaged;
              const over = rem < 0;
              return `
                <tr>
                  <td>
                    <div class="mono" style="font-weight:600">${esc(l.sku)}</div>
                    <div class="muted">${esc(l.description)} · Barcode ${esc(l.barcode)}</div>
                  </td>
                  <td><div class="mono">${esc(l.lot)}</div><div class="muted tabular-nums">${esc(l.expiry)}</div></td>
                  <td class="mono">${esc(l.location)}</td>
                  <td class="num">${l.expected} ${esc(l.uom)}</td>
                  <td class="num"><input type="number" min="0" class="nx-input rcv-qty-inp tabular-nums ${over ? 'is-invalid' : ''}" data-rcv-id="${l.id}" data-field="received" value="${l.received}" aria-label="Received quantity for ${esc(l.sku)}" /></td>
                  <td class="num"><input type="number" min="0" class="nx-input rcv-qty-inp tabular-nums" data-rcv-id="${l.id}" data-field="damaged" value="${l.damaged}" aria-label="Damaged quantity for ${esc(l.sku)}" /></td>
                  <td class="num">${over ? `<span class="txt-danger">${rem} (over)</span>` : `<strong>${rem}</strong>`}</td>
                </tr>
              `;
            }).join('')}
          </tbody>
        </table>
      </div>
    </section>
  `;
}

/* =========================== 6. ANALYTICS =========================== */
export function renderAnalyticsScreen(state) {
  const fac = getFacility(state.facilityId);
  const tab = state.analyticsTab;
  const periodOpts = [{ value: '7d', label: 'Last 7 days' }, { value: '30d', label: 'Last 30 days' }, { value: '90d', label: 'Last 90 days' }];

  return `
    <div class="screen-head">
      <div>
        <h1>Inventory & SLA Analytics</h1>
        <p class="muted">Advisory-only projections · Native currency partition: <strong>${esc(fac.currency)}</strong> · Freshness: 4m ago</p>
      </div>
      <div class="flex-row">
        <div style="width:160px">${renderCombobox({ id: 'an-period', label: 'Reporting period', value: state.analyticsPeriod, options: periodOpts, searchable: false })}</div>
        <button type="button" class="nx-btn nx-btn-secondary" id="an-refresh-btn">${icon('refresh', 14)} Refresh</button>
      </div>
    </div>

    <div class="nx-tabs" role="tablist" aria-label="Analytics views">
      <button type="button" class="nx-tab ${tab === 'overview' ? 'is-active' : ''}" role="tab" aria-selected="${tab === 'overview'}" data-an-tab="overview">Overview & trends</button>
      <button type="button" class="nx-tab ${tab === 'categories' ? 'is-active' : ''}" role="tab" aria-selected="${tab === 'categories'}" data-an-tab="categories">Category comparison</button>
      <button type="button" class="nx-tab ${tab === 'table' ? 'is-active' : ''}" role="tab" aria-selected="${tab === 'table'}" data-an-tab="table">Accessible data table</button>
    </div>

    ${tab === 'overview' ? `
      <div class="app-body-grid grid-2">
        <section class="nx-panel">
          <div class="panel-head"><h2>Daily throughput trend</h2><span class="muted">Advisory synthetic</span></div>
          ${renderThroughputChart(HOURLY_THROUGHPUT)}
        </section>
        <section class="nx-panel">
          <div class="panel-head"><h2>Turn days & SLA by category</h2></div>
          ${renderCategoryChart(ANALYTICS_CATEGORIES)}
        </section>
      </div>
    ` : tab === 'categories' ? `
      <section class="nx-panel">
        <div class="panel-head"><h2>Category utilization & SLA</h2><span class="muted">Window: ${esc(state.analyticsPeriod)}</span></div>
        ${renderCategoryChart(ANALYTICS_CATEGORIES)}
      </section>
    ` : `
      <section class="nx-panel nx-table-panel">
        <div class="nx-table-scroll" tabindex="0" role="region" aria-label="Analytics category table">
          <table class="nx-table">
            <thead><tr><th>Category</th><th class="num">SKUs</th><th class="num">Turn Days</th><th class="num">Rack Fill %</th><th class="num">SLA %</th><th class="num">Variance (NPR)</th></tr></thead>
            <tbody>
              ${ANALYTICS_CATEGORIES.map((c) => `
                <tr>
                  <td><strong>${esc(c.category)}</strong></td>
                  <td class="num">${c.skuCount}</td>
                  <td class="num">${c.turnDays.toFixed(1)}</td>
                  <td class="num">${c.fillPct}%</td>
                  <td class="num">${c.slaPct.toFixed(1)}%</td>
                  <td class="num ${c.varianceNPR < 0 ? 'txt-danger' : ''}">${c.varianceNPR.toLocaleString()}</td>
                </tr>
              `).join('')}
            </tbody>
          </table>
        </div>
      </section>
    `}
    <div class="nx-alert nx-alert-neutral"><div><strong>Data provenance:</strong> Computed from synthetic prototype fixtures. Native currency partitions are never silently summed across NPR, USD, and AED.</div></div>
  `;
}

/* =========================== 7. PUBLIC TRACKING =========================== */
export function renderTrackingScreen(state) {
  const mode = state.trackingMode;
  const sample = TRACKING_SAMPLES['NX-2026-KTM-8841'];

  return `
    <div class="screen-head">
      <div>
        <h1>Public Shipment Tracking</h1>
        <p class="muted">Privacy-masked milestone view · Never exposes internal JSON, trace IDs, or UUIDs.</p>
      </div>
      <div class="flex-row">
        <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" data-trk-mode="valid">Valid sample</button>
        <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" data-trk-mode="missing">Not found</button>
        <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" data-trk-mode="error">Service error</button>
      </div>
    </div>

    <section class="nx-panel trk-card">
      <form id="trk-form" class="flex-row">
        <div class="nx-search-wrap" style="flex:1;min-width:200px">
          ${icon('search', 15)}
          <input type="text" class="nx-input mono" id="trk-input" value="${esc(state.trackingQuery)}" placeholder="Enter tracking number (e.g. NX-2026-KTM-8841)" aria-label="Tracking reference" />
        </div>
        <button type="submit" class="nx-btn nx-btn-primary">Track shipment</button>
      </form>

      ${mode === 'valid' ? `
        <div class="trk-summary">
          <div><span class="muted">Tracking reference</span><div class="mono" style="font-weight:600;font-size:15px">${esc(sample.ref)}</div></div>
          <div><span class="muted">Status</span><div>${renderBadge(sample.status, 'badge-info')}</div></div>
          <div><span class="muted">Estimated delivery</span><div><strong>${esc(sample.eta)}</strong></div></div>
          <div><span class="muted">Carrier & load</span><div>${esc(sample.carrier)} · ${esc(sample.packages)}</div></div>
        </div>
        <div class="trk-timeline">
          ${sample.events.map((ev) => `
            <div class="trk-ev ${ev.done ? 'is-done' : ''}">
              <span class="trk-dot"></span>
              <div><strong>${esc(ev.note)}</strong><div class="muted">${esc(ev.location)} · ${esc(ev.time)}</div></div>
            </div>
          `).join('')}
        </div>
      ` : mode === 'missing' ? `
        <div class="error-state-box">
          ${icon('search', 28)}
          <h2>Shipment not found</h2>
          <p class="muted">We could not find an active shipment matching that tracking number. Double-check the reference or contact your fulfillment coordinator.</p>
          <button type="button" class="nx-btn nx-btn-secondary" data-trk-mode="valid">Load valid sample</button>
        </div>
      ` : `
        <div class="error-state-box">
          ${icon('alert', 28)}
          <h2>Tracking temporarily unavailable</h2>
          <p class="muted">We could not reach the carrier status feed right now. Please try again in a moment.</p>
          <button type="button" class="nx-btn nx-btn-primary" data-trk-mode="valid">${icon('refresh', 14)} Retry lookup</button>
        </div>
      `}
    </section>
  `;
}

/* =========================== 8. COMPONENT SHOWCASE =========================== */
export function renderComponentsScreen(state) {
  return `
    <div class="screen-head">
      <div><h1>Component Showcase</h1><p class="muted">Interactive, keyboard-accessible enterprise primitives rendered in this concept's visual language.</p></div>
      <div class="flex-row">
        <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" id="cmp-open-modal">Open form modal</button>
        <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" id="cmp-open-drawer">Open detail drawer</button>
        <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm" id="cmp-open-confirm">Confirm dialog</button>
        <button type="button" class="nx-btn nx-btn-primary nx-btn-sm" id="cmp-toast-btn">Trigger toast</button>
      </div>
    </div>

    <div class="app-body-grid grid-2">
      <section class="nx-panel">
        <div class="panel-head"><h2>Buttons & states</h2></div>
        <div class="flex-row">
          <button type="button" class="nx-btn nx-btn-primary">Primary</button>
          <button type="button" class="nx-btn nx-btn-secondary">Secondary</button>
          <button type="button" class="nx-btn nx-btn-ghost">Tertiary</button>
          <button type="button" class="nx-btn nx-btn-danger">Destructive</button>
          <button type="button" class="nx-btn nx-btn-primary" disabled>Disabled</button>
        </div>
        <div class="panel-head" style="margin-top:16px"><h2>Status labels</h2></div>
        <div class="flex-row">
          ${renderBadge('Available', 'badge-success')}
          ${renderBadge('Expiring', 'badge-warning')}
          ${renderBadge('Quarantine', 'badge-danger')}
          ${renderBadge('Advisory', 'badge-info')}
          ${renderBadge('No snapshot', 'badge-neutral')}
        </div>
      </section>

      <section class="nx-panel">
        <div class="panel-head"><h2>Premium searchable dropdowns</h2></div>
        <div class="app-body-grid" style="gap:10px">
          <div class="nx-field"><label>Hierarchical location selector</label>
            ${renderCombobox({ id: 'cmp-loc', label: 'Location hierarchy', value: state.demoLocations[0], options: LOCATION_HIERARCHY.map((l) => ({ value: l.id, label: l.short, sublabel: l.path })), iconName: 'pin' })}
          </div>
          <div class="nx-field"><label>Multi-select clients</label>
            ${renderCombobox({ id: 'cmp-clients', label: 'Select multiple clients', value: state.demoClients, multi: true, options: CLIENTS.map((c) => ({ value: c.id, short: c.code, label: c.name, sublabel: `${c.code} · ${c.tier}` })), iconName: 'building' })}
          </div>
        </div>
      </section>

      <section class="nx-panel">
        <div class="panel-head"><h2>Inputs & validation</h2></div>
        <div class="form-grid-2">
          <div class="nx-field"><label for="cmp-txt">Standard text</label><input id="cmp-txt" class="nx-input" value="KTM-COLD-ZONE-1" /></div>
          <div class="nx-field"><label for="cmp-num">Quantity + UOM</label><input id="cmp-num" type="number" class="nx-input tabular-nums" value="420" /></div>
          <div class="nx-field"><label for="cmp-ro">Read-only reference</label><input id="cmp-ro" class="nx-input mono" value="ASN-2026-1220-014" readonly /></div>
          <div class="nx-field"><label for="cmp-err">Validation error</label><input id="cmp-err" class="nx-input is-invalid" value="-12" /><span class="nx-field-err">Quantity cannot be negative.</span></div>
        </div>
      </section>

      <section class="nx-panel">
        <div class="panel-head"><h2>Feedback states</h2></div>
        <div class="app-body-grid" style="gap:10px">
          <div class="nx-alert nx-alert-info"><div><strong>Advisory:</strong> Data is scoped to active facility.</div></div>
          <div class="nx-alert nx-alert-warning"><div><strong>Stale:</strong> Last synced 2 hours ago.</div></div>
          <div><div class="nx-skel" style="width:60%;margin-bottom:6px"></div><div class="nx-skel" style="width:90%"></div></div>
        </div>
      </section>
    </div>
  `;
}

export function renderPreviewScreen(title) {
  return `
    <div class="screen-head"><div><h1>${esc(title)}</h1><p class="muted">Mapped navigation route — preview placeholder in Phase 7.7.4 prototypes.</p></div></div>
    <section class="nx-panel error-state-box">
      ${icon('layers', 28)}
      <h2>${esc(title)} — Planned Production Module</h2>
      <p class="muted">This existing production route is preserved in the redesigned navigation hierarchy. Use Control Tower, Inventory Balances, Inbound & Receiving, Master Data, Analytics, Tracking, or Component Showcase for full interactive prototype workflows.</p>
      <button type="button" class="nx-btn nx-btn-primary" data-nav="dashboard">Return to Control Tower</button>
    </section>
  `;
}
