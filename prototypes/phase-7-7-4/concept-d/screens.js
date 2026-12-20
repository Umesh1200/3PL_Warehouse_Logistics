/**
 * Concept D — Nexus3PL Enterprise (All 8 Refined Interactive Screens)
 */
import { FACILITIES, CLIENTS, LOCATIONS } from './data.js';
import { icon, esc, badge, combobox, renderThroughputChart } from './components.js';

const getClient = (id) => CLIENTS.find((c) => c.id === id);

/* ===== 1. LOGIN ===== */
export function renderLogin() {
  return `<div class="d-login-shell">
    <aside class="d-login-brand">
      <div class="d-login-mark">
        <img src="../assets/nexus-mark-light.svg" alt="Nexus3PL" width="34" height="34" />
        <div><strong>Nexus3PL</strong><span>Enterprise Warehouse & Logistics</span></div>
      </div>
      <div class="d-login-copy">
        <h1>Precision control across facilities, tenants, and carriers.</h1>
        <p>Unified inbound receiving, inventory governance, outbound fulfillment, dispatch, and multi-country financial intelligence.</p>
      </div>
      <div class="d-login-meta">
        <span>Kathmandu · NPR · Bikram Sambat</span>
        <span>Chicago · USD · Gregorian</span>
      </div>
    </aside>
    <main class="d-login-main">
      <div class="d-login-card">
        <h1>Sign in</h1>
        <p class="d-muted">Enter your work credentials to open the Nexus3PL Operations Portal.</p>
        <div id="d-login-alert"></div>
        <form id="d-login-form" class="d-form-stack" novalidate>
          <div class="d-field">
            <label for="dl-email">Work email<span class="d-req">*</span></label>
            <input id="dl-email" type="email" class="d-input" value="supervisor@nexus3pl.demo" placeholder="name@company.com" autocomplete="username" />
          </div>
          <div class="d-field">
            <label for="dl-pw">Password<span class="d-req">*</span></label>
            <div class="d-pw-wrap">
              <input id="dl-pw" type="password" class="d-input" value="demo-local-only" placeholder="Enter password" autocomplete="current-password" />
              <button type="button" class="d-icon-btn d-pw-eye" id="dl-pw-eye" aria-label="Show password">${icon('eye', 16)}</button>
            </div>
          </div>
          <label class="d-check-line"><input type="checkbox" checked /><span>Keep me signed in on this workstation</span></label>
          <button type="submit" class="d-btn d-btn-primary d-btn-full" id="dl-submit">Sign in</button>
        </form>
        <div class="d-login-foot">
          <a href="#tracking" data-nav="tracking" class="d-link">Public shipment tracking</a>
          <span class="d-muted">·</span>
          <a href="#dashboard" data-nav="dashboard" class="d-link">Enter demo workspace</a>
        </div>
      </div>
    </main>
  </div>`;
}

/* ===== 2. CONTROL TOWER ===== */
export function renderDashboard(state) {
  const fac = FACILITIES[state.facilityId];
  const ds = state.dashboardState;
  const isUnavail = ds === 'unavailable';
  const isPartial = ds === 'partial';
  const isStale = ds === 'stale';
  const isZero = ds === 'zero';
  const isRestr = ds === 'restricted';

  if (ds === 'error') {
    return `<div class="d-page-head"><div><h1>Control Tower</h1><p class="d-muted">${esc(fac.code)} · ${esc(fac.name)} · ${esc(fac.shift)}</p></div></div>
      <section class="d-sheet d-state-box" role="alert">
        ${icon('alert', 28)}<h2>Operational telemetry unavailable</h2>
        <p class="d-muted">The snapshot service did not respond. No placeholder zeros were substituted for missing operational data.</p>
        <button type="button" class="d-btn d-btn-primary" data-dash-act="retry">${icon('refresh', 14)} Retry connection</button>
      </section>`;
  }

  if (ds === 'loading') {
    return `<div class="d-page-head"><div><h1>Control Tower</h1><p class="d-muted">Synchronizing ${esc(fac.code)} shift telemetry…</p></div></div>
      <section class="d-kpi-band">${[1,2,3,4,5,6].map(() => `<div class="d-kpi"><div class="d-skel" style="width:55%"></div><div class="d-skel" style="width:72%;height:26px;margin-top:8px"></div></div>`).join('')}</section>
      <section class="d-sheet"><div class="d-skel" style="width:28%;margin-bottom:14px"></div><div class="d-skel" style="width:100%;height:190px"></div></section>`;
  }

  const fmt = (live, zero = '0', partialMiss = false) =>
    isUnavail ? '—' : isPartial && partialMiss ? 'Unavailable' : isZero ? zero : live;

  const healthText = isUnavail ? 'Health unavailable' : isZero ? 'Idle · Verified 0' : isPartial ? 'Partial evidence' : isStale ? 'Stale (2h 14m)' : `Health ${fac.healthScore}/100`;
  const healthTone = isUnavail || isStale ? 'warning' : isPartial ? 'info' : isZero ? 'neutral' : 'success';

  let banner = '';
  if (isUnavail) banner = `<div class="d-banner d-banner-warning" role="status"><div><strong>Projections unavailable:</strong> No snapshot has been computed for ${esc(fac.code)}. Missing figures show <code>—</code> rather than zero.</div><button type="button" class="d-btn d-btn-secondary d-btn-sm" data-dash-act="retry">Retry sync</button></div>`;
  else if (isStale) banner = `<div class="d-banner d-banner-warning" role="status"><div><strong>Stale snapshot:</strong> Data last refreshed 2h 14m ago (${esc(fac.timezone)}). Verify dock status before dispatching waves.</div><button type="button" class="d-btn d-btn-secondary d-btn-sm" data-dash-act="refresh">Refresh</button></div>`;
  else if (isPartial) banner = `<div class="d-banner d-banner-info" role="status"><div><strong>Partial evidence:</strong> Receiving and picking are live; rack utilization and cost projections are pending for this shift.</div></div>`;
  else if (isRestr) banner = `<div class="d-banner d-banner-neutral" role="status"><div><strong>Financial visibility restricted:</strong> Cost-to-serve is redacted for your role partition. Physical warehouse metrics remain visible.</div></div>`;
  else if (isZero) banner = `<div class="d-banner d-banner-neutral" role="status"><div><strong>Verified zero activity:</strong> Projection completed cleanly with zero recorded movements in this period.</div></div>`;

  const k = fac.kpis;
  const kpiItems = [
    { lbl: 'Inbound received', val: fmt(k.inbound.value.toLocaleString()), unit: k.inbound.unit, note: isUnavail || isZero ? 'No target delta' : `${k.inbound.delta} ${k.inbound.deltaNote}` },
    { lbl: 'Putaway completed', val: fmt(k.putaway.value.toLocaleString()), unit: k.putaway.unit, note: isUnavail || isZero ? '—' : `${k.putaway.delta} ${k.putaway.deltaNote}` },
    { lbl: 'Picking throughput', val: fmt(k.picking.value.toLocaleString()), unit: k.picking.unit, note: isUnavail || isZero ? '—' : `${k.picking.delta} ${k.picking.deltaNote}` },
    { lbl: 'Packed & manifested', val: fmt(k.packed.value.toLocaleString()), unit: k.packed.unit, note: isUnavail || isZero ? '—' : `${k.packed.delta} ${k.packed.deltaNote}` },
    { lbl: 'Rack utilization', val: fmt(`${k.utilization.value}%`, '0%', true), unit: '', note: isUnavail || isPartial ? 'Snapshot missing' : `${k.utilization.delta} ${k.utilization.deltaNote}` },
    { lbl: 'Cost-to-serve', val: isRestr ? 'Restricted' : fmt(k.costToServe.value, '—', true), unit: isRestr || isUnavail || isZero ? '' : k.costToServe.unit, note: isRestr ? 'Role-redacted' : isUnavail || isPartial ? 'Partition missing' : `${k.costToServe.delta} ${k.costToServe.deltaNote}` },
  ];

  const excs = isZero ? [] : fac.exceptions;
  const showTable = state.chartAsTable;

  return `
    <div class="d-page-head">
      <div>
        <div class="d-head-title-row">
          <h1>Control Tower</h1>
          ${badge(healthText, healthTone)}
        </div>
        <p class="d-muted d-tabular">${esc(fac.code)} · ${esc(fac.city)}, ${esc(fac.countryCode)} · ${esc(fac.shift)} · ${esc(fac.localDate)}${fac.dualDate !== 'Gregorian' ? ` (${esc(fac.dualDate)})` : ''} · ${esc(fac.localTime)} · Synced ${esc(fac.lastSync)}</p>
      </div>
      <div class="d-actions-row">
        <button type="button" class="d-btn d-btn-primary d-btn-sm" data-nav="receiving">${icon('inbound', 14)} Open receiving</button>
        <button type="button" class="d-btn d-btn-secondary d-btn-sm" data-dash-act="refresh" aria-label="Refresh Control Tower">${icon('refresh', 14)} Refresh</button>
      </div>
    </div>

    ${banner}

    <section class="d-kpi-band" aria-label="Operational KPIs">
      ${kpiItems.map((it) => `<div class="d-kpi">
        <div class="d-kpi-lbl">${esc(it.lbl)}</div>
        <div class="d-kpi-val d-tabular">${esc(it.val)}${it.unit ? `<span class="d-kpi-unit"> ${esc(it.unit)}</span>` : ''}</div>
        <div class="d-kpi-note">${esc(it.note)}</div>
      </div>`).join('')}
    </section>

    <div class="d-ct-split">
      <section class="d-sheet">
        <div class="d-sheet-head">
          <div>
            <h2>Actionable exceptions</h2>
            <p class="d-muted">Scoped strictly to ${esc(fac.code)} (${esc(fac.city)})</p>
          </div>
          ${badge(`${excs.length} open`, excs.length ? 'warning' : 'neutral')}
        </div>
        ${excs.length ? excs.map((ex) => `<div class="d-exc-item">
          <div class="d-exc-left">
            <div class="d-exc-top">${badge(ex.priority, ex.priority === 'Critical' ? 'danger' : ex.priority === 'High' ? 'warning' : 'info')}<span class="d-exc-type">${esc(ex.type)}</span><span class="d-muted d-tabular">· ${esc(ex.age)} · ${esc(ex.sla)}</span></div>
            <div class="d-exc-title">${esc(ex.target)}</div>
            <div class="d-muted">${esc(ex.meta)}</div>
          </div>
          <button type="button" class="d-btn d-btn-secondary d-btn-sm" data-nav="${ex.route}">${esc(ex.action)}</button>
        </div>`).join('') : '<div class="d-empty-inline">No open exceptions for this verified zero period.</div>'}
      </section>

      <section class="d-sheet">
        <div class="d-sheet-head">
          <div>
            <h2>Hourly physical throughput</h2>
            <p class="d-muted">Actual vs planned target · units/hour (${esc(fac.timezone)})</p>
          </div>
          <div class="d-actions-row">
            <button type="button" class="d-btn d-btn-ghost d-btn-sm" id="d-toggle-target" aria-pressed="${state.showTargetLine}">${state.showTargetLine ? 'Hide target' : 'Show target'}</button>
            <button type="button" class="d-btn d-btn-secondary d-btn-sm" id="d-toggle-chart-tbl" aria-label="Toggle throughput table view">${icon(showTable ? 'chart' : 'table', 14)} ${showTable ? 'Chart' : 'Table'}</button>
          </div>
        </div>
        ${showTable
          ? `<div class="d-tbl-scroll" tabindex="0" role="region" aria-label="Hourly throughput data table"><table class="d-table"><thead><tr><th>Hour</th><th class="num">Actual (u/hr)</th><th class="num">Planned (u/hr)</th><th class="num">Variance</th></tr></thead><tbody>${fac.hourly.map((h) => `<tr><td class="d-mono">${esc(h.hour)}</td><td class="num">${isZero ? 0 : h.actual}</td><td class="num">${isZero ? 0 : h.planned}</td><td class="num ${!isZero && h.actual < h.planned ? 'd-txt-danger' : ''}">${isZero ? '0' : `${h.actual - h.planned >= 0 ? '+' : ''}${h.actual - h.planned}`}</td></tr>`).join('')}</tbody></table></div>`
          : `${renderThroughputChart(fac.hourly, { empty: isUnavail, zero: isZero, showTarget: state.showTargetLine })}
             <div class="d-chart-legend"><span><i class="d-leg-bar"></i>Actual (units/hr)</span><span><i class="d-leg-line"></i>Planned target</span></div>`}
      </section>
    </div>

    <section class="d-sheet">
      <div class="d-sheet-head">
        <div><h2>Workflow & bottleneck pipeline</h2><p class="d-muted">Click any stage to inspect queue details</p></div>
        <div class="d-actions-row">
          <button type="button" class="d-btn d-btn-ghost d-btn-sm" data-nav="inventory">Stock balances</button>
          <button type="button" class="d-btn d-btn-ghost d-btn-sm" data-nav="analytics">Full analytics →</button>
        </div>
      </div>
      <div class="d-pipeline">
        ${fac.pipeline.map((p, idx) => `<button type="button" class="d-pipe-step" data-pipe-id="${p.id}">
          <div class="d-pipe-top"><span class="d-pipe-num">${idx + 1}</span><strong>${esc(p.stage)}</strong>${badge(isUnavail ? 'No data' : isZero ? 'Idle' : p.state, isUnavail || isZero ? 'neutral' : p.tone)}</div>
          <div class="d-pipe-metrics d-tabular"><span>${esc(isUnavail ? '—' : isZero ? '0' : p.queue)}</span><span class="d-muted">${esc(isUnavail ? '—' : isZero ? '0m' : p.wait)}</span></div>
        </button>`).join('')}
      </div>
    </section>
  `;
}

/* ===== 3. INVENTORY BALANCES (PINNED + RESIZABLE + ROW ACTION MENU) ===== */
export function getFilteredInv(state) {
  const f = state.invFilters;
  const q = f.q.trim().toLowerCase();
  return state.inventory.filter((r) => {
    if (r.facilityId !== state.facilityId) return false;
    if (f.status !== 'ALL' && r.status !== f.status) return false;
    if (f.client !== 'ALL' && r.clientId !== f.client) return false;
    if (q && !`${r.sku} ${r.name} ${r.barcode} ${r.lot} ${r.loc}`.toLowerCase().includes(q)) return false;
    return true;
  }).sort((a, b) => {
    const col = f.sortBy;
    const va = col === 'total' ? a.avail + a.alloc + a.quar + a.dmg : a[col];
    const vb = col === 'total' ? b.avail + b.alloc + b.quar + b.dmg : b[col];
    return typeof va === 'number' ? (f.sortDir === 'asc' ? va - vb : vb - va) : (f.sortDir === 'asc' ? String(va).localeCompare(String(vb)) : String(vb).localeCompare(String(va)));
  });
}

export function renderInventory(state) {
  const fac = FACILITIES[state.facilityId];
  const f = state.invFilters;
  const rows = getFilteredInv(state);
  const totalPages = Math.max(1, Math.ceil(rows.length / f.pageSize));
  const page = Math.min(Math.max(1, f.page), totalPages);
  const slice = rows.slice((page - 1) * f.pageSize, page * f.pageSize);
  const c = state.invCols;
  const arrow = (k) => f.sortBy === k ? (f.sortDir === 'asc' ? ' ↑' : ' ↓') : '';
  const chips = [];
  if (f.q) chips.push({ k: 'q', lbl: `Search: ${f.q}` });
  if (f.status !== 'ALL') chips.push({ k: 'status', lbl: `Status: ${f.status}` });
  if (f.client !== 'ALL') chips.push({ k: 'client', lbl: `Client: ${getClient(f.client)?.code || f.client}` });

  const skuW = state.colWidths.sku || 185;
  const prodW = state.colWidths.name || 210;

  return `
    <div class="d-page-head">
      <div>
        <h1>Inventory balances</h1>
        <p class="d-muted d-tabular">${rows.length} SKU-lot records in ${esc(fac.code)} (${esc(fac.city)}) · Pinned SKU & Actions · Drag header border to resize</p>
      </div>
      <div class="d-actions-row">
        <div class="d-segmented" role="group" aria-label="Row density">
          <button type="button" class="${state.density === 'compact' ? 'is-on' : ''}" data-set-density="compact">Compact</button>
          <button type="button" class="${state.density === 'comfortable' ? 'is-on' : ''}" data-set-density="comfortable">Comfortable</button>
        </div>
        <button type="button" class="d-btn d-btn-secondary d-btn-sm" id="d-inv-cols">${icon('columns', 14)} Columns</button>
      </div>
    </div>

    <section class="d-sheet d-sheet-flush">
      <div class="d-tbl-toolbar">
        <div class="d-search-wrap d-inv-q">
          ${icon('search', 14)}
          <input type="text" class="d-input" id="d-inv-search" value="${esc(f.q)}" placeholder="Search SKU, description, barcode, or lot…" aria-label="Search inventory" />
        </div>
        <div class="d-flt-cb">${combobox({ id: 'd-inv-client', label: 'Filter by client', value: f.client, options: [{ value: 'ALL', label: 'All clients' }, ...CLIENTS.map((cl) => ({ value: cl.id, label: cl.name, sublabel: cl.code }))], iconName: 'building' })}</div>
        <div class="d-flt-cb-sm">${combobox({ id: 'd-inv-status', label: 'Filter by status', value: f.status, options: ['ALL', 'Available', 'Low Stock', 'Expiring', 'Quarantine', 'Damaged', 'Out of Stock'].map((s) => ({ value: s, label: s === 'ALL' ? 'All statuses' : s })), searchable: false })}</div>
      </div>
      ${chips.length ? `<div class="d-chips-row">${chips.map((ch) => `<button type="button" class="d-chip" data-clr-chip="${ch.k}">${esc(ch.lbl)} ${icon('close', 11)}</button>`).join('')}<button type="button" class="d-btn d-btn-ghost d-btn-sm" id="d-inv-clr-all">Clear all</button></div>` : ''}
      ${state.invSelected.length ? `<div class="d-bulk-bar"><strong>${state.invSelected.length} selected</strong><button type="button" class="d-btn d-btn-secondary d-btn-sm" id="d-bulk-count">Schedule cycle count</button><button type="button" class="d-btn d-btn-ghost d-btn-sm" id="d-bulk-clr">Clear</button></div>` : ''}

      <div class="d-tbl-scroll d-inv-desktop density-${state.density}" tabindex="0" role="region" aria-label="Inventory balances table">
        <table class="d-table d-table-pinned">
          <thead>
            <tr>
              <th class="d-pin-chk"><input type="checkbox" id="d-sel-all" aria-label="Select all visible rows" ${slice.length && slice.every((r) => state.invSelected.includes(r.id)) ? 'checked' : ''} /></th>
              <th class="d-pin-left" style="width:${skuW}px;min-width:${skuW}px"><button type="button" class="d-sort" data-dsort="sku">SKU / Barcode${arrow('sku')}</button><span class="d-resizer" data-resize="sku" title="Drag to resize column"></span></th>
              ${c.name ? `<th style="width:${prodW}px;min-width:${prodW}px"><button type="button" class="d-sort" data-dsort="name">Product${arrow('name')}</button><span class="d-resizer" data-resize="name" title="Drag to resize column"></span></th>` : ''}
              ${c.loc ? `<th>Location</th>` : ''}
              ${c.lot ? `<th>Lot / Expiry</th>` : ''}
              ${c.avail ? `<th class="num"><button type="button" class="d-sort" data-dsort="avail">Available${arrow('avail')}</button></th>` : ''}
              ${c.alloc ? `<th class="num">Allocated</th>` : ''}
              ${c.quar ? `<th class="num">Quarantine</th>` : ''}
              ${c.dmg ? `<th class="num">Damaged</th>` : ''}
              <th class="num"><button type="button" class="d-sort" data-dsort="total">Total${arrow('total')}</button></th>
              <th>Status</th>
              <th class="d-pin-right">Actions</th>
            </tr>
          </thead>
          <tbody>
            ${slice.map((r) => {
              const tot = r.avail + r.alloc + r.quar + r.dmg;
              const isSel = state.invSelected.includes(r.id);
              return `<tr class="${isSel ? 'is-sel' : ''}">
                <td class="d-pin-chk"><input type="checkbox" class="d-row-chk" data-id="${r.id}" aria-label="Select ${esc(r.sku)}" ${isSel ? 'checked' : ''} /></td>
                <td class="d-pin-left"><div class="d-cell-sku d-mono" title="${esc(r.sku)}">${esc(r.sku)}</div><div class="d-muted d-mono">${esc(r.barcode)}</div></td>
                ${c.name ? `<td><div class="d-cell-name" title="${esc(r.name)}">${esc(r.name)}</div><div class="d-muted">${esc(getClient(r.clientId)?.name || r.clientId)}</div></td>` : ''}
                ${c.loc ? `<td class="d-mono d-nowrap">${esc(r.loc)}</td>` : ''}
                ${c.lot ? `<td class="d-nowrap"><div class="d-mono">${esc(r.lot)}</div><div class="d-muted d-tabular">${esc(r.expiry)}</div></td>` : ''}
                ${c.avail ? `<td class="num">${r.avail.toLocaleString()}</td>` : ''}
                ${c.alloc ? `<td class="num">${r.alloc.toLocaleString()}</td>` : ''}
                ${c.quar ? `<td class="num">${r.quar ? `<span class="d-txt-danger">${r.quar}</span>` : '0'}</td>` : ''}
                ${c.dmg ? `<td class="num">${r.dmg || '0'}</td>` : ''}
                <td class="num d-nowrap"><strong>${tot.toLocaleString()}</strong> <span class="d-muted">${esc(r.uom)}</span></td>
                <td class="d-nowrap">${badge(r.status)}</td>
                <td class="d-pin-right"><div class="d-actions-row" style="flex-wrap:nowrap"><button type="button" class="d-btn d-btn-secondary d-btn-sm" data-inv-view="${r.id}">Detail</button><button type="button" class="d-icon-btn d-btn-xs" data-inv-menu="${r.id}" aria-label="More actions for ${esc(r.sku)}">${icon('more', 15)}</button></div></td>
              </tr>`;
            }).join('') || '<tr><td colspan="12" class="d-empty-td">No inventory records match the current filters.</td></tr>'}
          </tbody>
        </table>
      </div>

      <div class="d-inv-mobile">
        ${slice.map((r) => {
          const tot = r.avail + r.alloc + r.quar + r.dmg;
          return `<div class="d-m-card">
            <div class="d-between"><span class="d-mono" style="font-weight:600;word-break:break-all">${esc(r.sku)}</span>${badge(r.status)}</div>
            <div style="font-size:13px">${esc(r.name)}</div>
            <div class="d-m-nums d-tabular"><span>Avail <strong>${r.avail}</strong></span><span>Alloc <strong>${r.alloc}</strong></span><span>Total <strong>${tot} ${esc(r.uom)}</strong></span></div>
            <div class="d-between"><span class="d-muted d-mono">${esc(r.loc)}</span><button type="button" class="d-btn d-btn-secondary d-btn-sm" data-inv-view="${r.id}">Detail</button></div>
          </div>`;
        }).join('') || '<div class="d-empty-inline">No matching records.</div>'}
      </div>

      <div class="d-pager">
        <span class="d-muted d-tabular">Showing ${rows.length ? (page - 1) * f.pageSize + 1 : 0}–${Math.min(page * f.pageSize, rows.length)} of ${rows.length}</span>
        <div class="d-actions-row">
          <div style="width:112px">${combobox({ id: 'd-inv-psize', label: 'Rows per page', value: String(f.pageSize), options: ['10', '20', '24'].map((n) => ({ value: n, label: `${n} / page` })), searchable: false })}</div>
          <button type="button" class="d-btn d-btn-secondary d-btn-sm" id="d-inv-prev" ${page <= 1 ? 'disabled' : ''}>Previous</button>
          <span class="d-muted d-tabular">Page ${page} / ${totalPages}</span>
          <button type="button" class="d-btn d-btn-secondary d-btn-sm" id="d-inv-next" ${page >= totalPages ? 'disabled' : ''}>Next</button>
        </div>
      </div>
    </section>
  `;
}

/* ===== 4. COUNTRY MASTER ===== */
export function renderMaster(state) {
  const q = state.masterSearch.trim().toLowerCase();
  const rows = state.countries.filter((c) => (state.masterStatus === 'ALL' || c.status === state.masterStatus) && (!q || `${c.iso2} ${c.iso3} ${c.name} ${c.currency} ${c.timezone}`.toLowerCase().includes(q)));
  return `<div class="d-page-head">
      <div><h1>Country Master</h1><p class="d-muted">ISO-3166 jurisdictions, currencies, IANA timezones, and statutory calendars.</p></div>
      <button type="button" class="d-btn d-btn-primary" id="d-mdm-new">${icon('plus', 15)} New country</button>
    </div>
    <section class="d-sheet d-sheet-flush">
      <div class="d-tbl-toolbar">
        <div class="d-search-wrap" style="flex:1;min-width:180px">${icon('search', 14)}<input id="d-mdm-q" class="d-input" value="${esc(state.masterSearch)}" placeholder="Search ISO, country, currency, or timezone…" aria-label="Search country master" /></div>
        <div style="width:160px">${combobox({ id: 'd-mdm-st', label: 'Filter country status', value: state.masterStatus, options: [{ value: 'ALL', label: 'All statuses' }, { value: 'Active', label: 'Active' }, { value: 'Inactive', label: 'Inactive' }], searchable: false })}</div>
      </div>
      <div class="d-tbl-scroll" tabindex="0" role="region" aria-label="Country master table">
        <table class="d-table">
          <thead><tr><th>ISO</th><th>Country</th><th>Currency</th><th>Timezone</th><th>Calendar</th><th>VAT / Tax</th><th>Status</th><th>Actions</th></tr></thead>
          <tbody>
            ${rows.map((c) => `<tr>
              <td class="d-mono"><strong>${esc(c.iso2)}</strong> <span class="d-muted">${esc(c.iso3)}</span></td>
              <td><strong>${esc(c.name)}</strong></td>
              <td class="d-mono">${esc(c.currency)}</td>
              <td class="d-mono d-muted">${esc(c.timezone)}</td>
              <td>${esc(c.calendar)}</td>
              <td class="d-tabular">${esc(c.vatRate)}</td>
              <td>${badge(c.status)}</td>
              <td class="d-nowrap"><div class="d-actions-row" style="flex-wrap:nowrap"><button type="button" class="d-btn d-btn-secondary d-btn-sm" data-dm-view="${c.id}">View</button><button type="button" class="d-btn d-btn-secondary d-btn-sm" data-dm-edit="${c.id}">Edit</button>${c.status === 'Active' ? `<button type="button" class="d-btn d-btn-ghost d-btn-sm" data-dm-deact="${c.id}">Deactivate</button>` : ''}</div></td>
            </tr>`).join('') || '<tr><td colspan="8" class="d-empty-td">No matching countries.</td></tr>'}
          </tbody>
        </table>
      </div>
    </section>`;
}

/* ===== 5. RECEIVING ===== */
export function renderReceiving(state) {
  const r = state.receivingByFac[state.facilityId];
  const fac = FACILITIES[state.facilityId];
  const exp = r.lines.reduce((s, l) => s + l.expected, 0);
  const rec = r.lines.reduce((s, l) => s + l.received, 0);
  const dmg = r.lines.reduce((s, l) => s + l.damaged, 0);
  const rem = Math.max(0, exp - rec - dmg);

  return `<div class="d-page-head">
      <div>
        <div class="d-head-title-row"><h1>Inbound & Receiving</h1>${badge(r.status)}</div>
        <p class="d-muted">${esc(fac.code)} · ${esc(r.asnNumber)} · ${esc(r.supplier)} · ${esc(r.dock)}</p>
      </div>
      <button type="button" class="d-btn d-btn-primary" id="d-rcv-confirm">${icon('check', 15)} Confirm receipt</button>
    </div>
    <section class="d-kpi-band d-kpi-band-4">
      <div class="d-kpi"><div class="d-kpi-lbl">Expected</div><div class="d-kpi-val d-tabular">${exp}</div></div>
      <div class="d-kpi"><div class="d-kpi-lbl">Received</div><div class="d-kpi-val d-tabular">${rec}</div></div>
      <div class="d-kpi"><div class="d-kpi-lbl">Damaged</div><div class="d-kpi-val d-tabular">${dmg}</div></div>
      <div class="d-kpi"><div class="d-kpi-lbl">Remaining</div><div class="d-kpi-val d-tabular">${rem}</div></div>
    </section>
    <section class="d-sheet">
      <form id="d-rcv-form" class="d-rcv-bar">
        <div class="d-search-wrap" style="flex:1;min-width:190px">${icon('barcode', 16)}<input type="text" class="d-input d-mono" id="d-rcv-inp" placeholder="Scan barcode (e.g. ${esc(r.lines[r.lines.length - 1].barcode)}) and press Enter…" aria-label="Barcode scanner input" /></div>
        <button type="submit" class="d-btn d-btn-primary">Scan +1</button>
      </form>
      <p class="d-muted" style="margin-top:6px">Keyboard-first scanner mode: focus remains in the barcode box after each scan.</p>
    </section>
    <section class="d-sheet d-sheet-flush">
      <div class="d-tbl-scroll" tabindex="0" role="region" aria-label="Receiving ASN lines">
        <table class="d-table">
          <thead><tr><th>SKU & Description</th><th>Lot / Expiry</th><th>Putaway Bin</th><th class="num">Expected</th><th class="num">Received</th><th class="num">Damaged</th><th class="num">Remaining</th></tr></thead>
          <tbody>
            ${r.lines.map((l) => {
              const lr = l.expected - l.received - l.damaged;
              return `<tr>
                <td><div class="d-mono" style="font-weight:600">${esc(l.sku)}</div><div class="d-muted">${esc(l.desc)} · ${esc(l.barcode)}</div></td>
                <td class="d-nowrap"><div class="d-mono">${esc(l.lot)}</div><div class="d-muted d-tabular">${esc(l.expiry)}</div></td>
                <td class="d-mono d-nowrap">${esc(l.loc)}</td>
                <td class="num d-nowrap">${l.expected} ${esc(l.uom)}</td>
                <td class="num"><input type="number" min="0" class="d-input d-qty-inp d-tabular ${lr < 0 ? 'is-invalid' : ''}" data-rl="${l.id}" data-f="received" value="${l.received}" aria-label="Received qty for ${esc(l.sku)}" /></td>
                <td class="num"><input type="number" min="0" class="d-input d-qty-inp d-tabular" data-rl="${l.id}" data-f="damaged" value="${l.damaged}" aria-label="Damaged qty for ${esc(l.sku)}" /></td>
                <td class="num d-nowrap">${lr < 0 ? `<span class="d-txt-danger">${lr} over</span>` : `<strong>${lr}</strong>`}</td>
              </tr>`;
            }).join('')}
          </tbody>
        </table>
      </div>
    </section>`;
}

/* ===== 6. ANALYTICS ===== */
export function renderAnalytics(state) {
  const fac = FACILITIES[state.facilityId];
  const maxTurn = Math.max(...fac.categories.map((x) => x.turnDays), 1);
  return `<div class="d-page-head">
      <div><h1>Inventory & SLA Analytics</h1><p class="d-muted">Advisory-only · ${esc(fac.code)} · Native currency partition: <strong>${esc(fac.currency)}</strong> · Freshness: ${esc(fac.lastSync)}</p></div>
      <div class="d-actions-row">
        <div style="width:150px">${combobox({ id: 'd-an-per', label: 'Reporting period', value: state.analyticsPeriod, options: [{ value: '7d', label: 'Last 7 days' }, { value: '30d', label: 'Last 30 days' }, { value: '90d', label: 'Last 90 days' }], searchable: false })}</div>
      </div>
    </div>
    <div class="d-tabs" role="tablist" aria-label="Analytics views">
      <button type="button" class="d-tab ${state.analyticsTab === 'overview' ? 'is-on' : ''}" role="tab" aria-selected="${state.analyticsTab === 'overview'}" data-dat="overview">Throughput & Turn</button>
      <button type="button" class="d-tab ${state.analyticsTab === 'table' ? 'is-on' : ''}" role="tab" aria-selected="${state.analyticsTab === 'table'}" data-dat="table">Partition Table</button>
    </div>
    ${state.analyticsTab === 'overview' ? `<div class="d-grid-2">
      <section class="d-sheet"><div class="d-sheet-head"><h2>Hourly throughput vs plan</h2><span class="d-muted">units/hour</span></div>${renderThroughputChart(fac.hourly, { showTarget: true })}</section>
      <section class="d-sheet"><div class="d-sheet-head"><h2>Inventory turn days</h2><span class="d-muted">${esc(fac.city)}</span></div>
        <div class="d-cat-bars">${fac.categories.map((c) => `<div><div class="d-between" style="font-size:12.5px;margin-bottom:4px"><span>${esc(c.category)}</span><span class="d-tabular">${c.turnDays.toFixed(1)}d · ${c.slaPct}% SLA</span></div><div class="d-bar-track"><div class="d-bar-fill" style="width:${Math.round(c.turnDays / maxTurn * 100)}%"></div></div></div>`).join('')}</div>
      </section>
    </div>` : `<section class="d-sheet d-sheet-flush"><div class="d-tbl-scroll" tabindex="0" role="region" aria-label="Category analytics table"><table class="d-table"><thead><tr><th>Category</th><th class="num">SKUs</th><th class="num">Turn Days</th><th class="num">Fill %</th><th class="num">SLA %</th><th class="num">Variance (${esc(fac.currency)})</th></tr></thead><tbody>${fac.categories.map((c) => `<tr><td><strong>${esc(c.category)}</strong></td><td class="num">${c.skus}</td><td class="num">${c.turnDays.toFixed(1)}</td><td class="num">${c.fillPct}%</td><td class="num">${c.slaPct.toFixed(1)}%</td><td class="num ${c.variance < 0 ? 'd-txt-danger' : ''}">${c.variance.toLocaleString()}</td></tr>`).join('')}</tbody></table></div></section>`}
    <div class="d-banner d-banner-neutral"><div><strong>Evidence disclosure:</strong> Native currency partitions (${esc(fac.currency)}) are never summed across countries without explicit FX conversion.</div></div>`;
}

/* ===== 7. PUBLIC TRACKING ===== */
export function renderTracking(state) {
  const mode = state.trackingMode;
  return `<div class="d-page-head">
      <div><h1>Public Shipment Tracking</h1><p class="d-muted">Privacy-masked delivery milestones · Never exposes internal JSON or trace IDs.</p></div>
      <div class="d-segmented" role="group" aria-label="Tracking preview state">
        <button type="button" class="${mode === 'valid' ? 'is-on' : ''}" data-tm="valid">Valid</button>
        <button type="button" class="${mode === 'missing' ? 'is-on' : ''}" data-tm="missing">Not found</button>
        <button type="button" class="${mode === 'error' ? 'is-on' : ''}" data-tm="error">Error</button>
      </div>
    </div>
    <section class="d-sheet">
      <form id="d-trk-form" class="d-rcv-bar">
        <div class="d-search-wrap" style="flex:1;min-width:190px">${icon('search', 14)}<input id="d-trk-q" class="d-input d-mono" value="${esc(state.trackingQuery)}" aria-label="Tracking number" placeholder="Enter tracking number…" /></div>
        <button type="submit" class="d-btn d-btn-primary">Track</button>
      </form>
      ${mode === 'valid' ? `<div class="d-trk-meta">
        <div><span class="d-muted">Reference</span><strong class="d-mono">NX-2026-KTM-8841</strong></div>
        <div><span class="d-muted">Status</span>${badge('In Transit', 'info')}</div>
        <div><span class="d-muted">ETA</span><strong>Dec 21, 2026 · 14:30 NPT (2083-09-06 BS)</strong></div>
        <div><span class="d-muted">Carrier</span><span>Nexus Express Regional · 4 cartons · 18.4 kg</span></div>
      </div><div class="d-timeline">
        <div class="d-tl-item is-done"><i></i><div><strong>Departed Mugling Transit Hub</strong><div class="d-muted">Dec 20, 17:15 NPT</div></div></div>
        <div class="d-tl-item is-done"><i></i><div><strong>Manifested at Kathmandu Fulfillment</strong><div class="d-muted">Dec 20, 11:40 NPT</div></div></div>
        <div class="d-tl-item"><i></i><div><strong>Scheduled delivery · Pokhara Medical DC</strong><div class="d-muted">Expected Dec 21</div></div></div>
      </div>` : mode === 'missing' ? `<div class="d-state-box">${icon('search', 26)}<h2>Shipment not found</h2><p class="d-muted">No active shipment matches that tracking reference. Verify the code and try again.</p><button type="button" class="d-btn d-btn-secondary" data-tm="valid">View sample shipment</button></div>`
      : `<div class="d-state-box">${icon('alert', 26)}<h2>Tracking temporarily unavailable</h2><p class="d-muted">Carrier telemetry could not be reached right now. Please retry shortly.</p><button type="button" class="d-btn d-btn-primary" data-tm="valid">${icon('refresh', 14)} Retry</button></div>`}
    </section>`;
}

/* ===== 8. COMPONENT SHOWCASE ===== */
export function renderComponents(state) {
  return `<div class="d-page-head">
      <div><h1>Component Showcase</h1><p class="d-muted">Complete Concept D enterprise design system — Inter variable + Noto Sans Devanagari (नेपाली), single-step comboboxes, overlays & feedback.</p></div>
      <div class="d-actions-row">
        <div class="d-split-btn">
          <button type="button" class="d-btn d-btn-primary d-btn-sm" id="dc-modal">Open modal</button>
          <button type="button" class="d-btn d-btn-primary d-btn-sm d-split-arrow" id="dc-drawer" aria-label="Open drawer">${icon('chevronDown', 13)}</button>
        </div>
        <button type="button" class="d-btn d-btn-secondary d-btn-sm" id="dc-toast">Toast</button>
      </div>
    </div>
    <div class="d-grid-2">
      <section class="d-sheet"><div class="d-sheet-head"><h2>Buttons & Segmented Controls</h2></div>
        <div class="d-actions-row" style="margin-bottom:14px">
          <button type="button" class="d-btn d-btn-primary">Primary</button>
          <button type="button" class="d-btn d-btn-secondary">Secondary</button>
          <button type="button" class="d-btn d-btn-ghost">Ghost</button>
          <button type="button" class="d-btn d-btn-danger">Destructive</button>
          <button type="button" class="d-btn d-btn-primary" disabled>Disabled</button>
        </div>
        <div class="d-actions-row">${badge('Available', 'success')}${badge('Expiring', 'warning')}${badge('Quarantine', 'danger')}${badge('Advisory', 'info')}${badge('Restricted', 'neutral')}</div>
      </section>
      <section class="d-sheet"><div class="d-sheet-head"><h2>Searchable & Hierarchical Selectors</h2></div>
        <div class="d-form-stack">
          <div class="d-field"><label>Hierarchical location (single-step keyboard nav)</label>${combobox({ id: 'dc-loc', label: 'Hierarchical location', value: state.demoLoc, options: LOCATIONS.map((l) => ({ value: l.id, label: l.short, sublabel: l.path })), iconName: 'pin' })}</div>
          <div class="d-field"><label>Multi-select clients</label>${combobox({ id: 'dc-cli', label: 'Select clients', value: state.demoClients, multi: true, options: CLIENTS.map((c) => ({ value: c.id, short: c.code, label: c.name, sublabel: `${c.code} · ${c.tier}` })), iconName: 'building' })}</div>
        </div>
      </section>
      <section class="d-sheet"><div class="d-sheet-head"><h2>Inputs, Dates & Devanagari Readiness</h2></div>
        <div class="d-grid-2">
          <div class="d-field"><label for="dc-g">Gregorian / Bikram Sambat</label><input id="dc-g" class="d-input d-tabular" value="2026-12-20 · २०८३-०९-०५ BS" readonly /></div>
          <div class="d-field"><label for="dc-err">Invalid quantity</label><input id="dc-err" class="d-input is-invalid d-tabular" value="-5" /><span class="d-err-txt">Must be 0 or greater.</span></div>
          <div class="d-field"><label for="dc-np">Nepali facility script check</label><input id="dc-np" class="d-input" value="काठमाडौँ गोदाम केंद्र (FAC-KTM1)" readonly /></div>
          <div class="d-field"><label>Permission-restricted state</label><div class="d-banner d-banner-neutral" style="padding:7px 10px">${icon('lock', 14)}<span>Labor cost restricted</span></div></div>
        </div>
      </section>
      <section class="d-sheet"><div class="d-sheet-head"><h2>Toggles, Radios & Feedback</h2></div>
        <div class="d-form-stack">
          <label class="d-check-line"><input type="checkbox" checked /><span>Enable FEFO cold-chain allocation priority</span></label>
          <div class="d-actions-row"><label class="d-check-line"><input type="radio" name="d-rad" checked /><span>Auto-hold damaged</span></label><label class="d-check-line"><input type="radio" name="d-rad" /><span>Notify QA only</span></label></div>
          <div class="d-banner d-banner-warning" style="padding:8px 12px"><div><strong>Skeleton & Alert:</strong> Advisory states preserve truthful operational clarity.</div></div>
          <div class="d-skel" style="width:65%"></div>
        </div>
      </section>
    </div>`;
}

export function renderPreview(title) {
  return `<div class="d-page-head"><div><h1>${esc(title)}</h1><p class="d-muted">Preserved route in Nexus3PL navigation hierarchy.</p></div></div>
    <section class="d-sheet d-state-box">${icon('grid', 26)}<h2>${esc(title)}</h2><p class="d-muted">This module is mapped in the enterprise IA and scheduled for Phase 7.7.9–7.7.13 migration.</p><button type="button" class="d-btn d-btn-primary" data-nav="dashboard">Back to Control Tower</button></section>`;
}
