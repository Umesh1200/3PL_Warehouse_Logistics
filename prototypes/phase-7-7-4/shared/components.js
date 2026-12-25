/**
 * Accessible, zero-dependency shared interactive primitives for Nexus3PL Phase 7.7.4.
 */

const ICON_PATHS = {
  dashboard: '<rect x="3" y="3" width="7" height="7" rx="1"/><rect x="14" y="3" width="7" height="7" rx="1"/><rect x="14" y="14" width="7" height="7" rx="1"/><rect x="3" y="14" width="7" height="7" rx="1"/>',
  inbound: '<path d="M12 3v12m0 0-4-4m4 4 4-4"/><path d="M4 17v2a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-2"/>',
  boxes: '<path d="m7.5 4.27 9 5.15"/><path d="M21 8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16Z"/><path d="m3.3 7 8.7 5 8.7-5"/><path d="M12 22V12"/>',
  move: '<path d="m18 8 4 4-4 4"/><path d="M2 12h20"/>',
  send: '<path d="m22 2-7 20-4-9-9-4Z"/><path d="M22 2 11 13"/>',
  layers: '<path d="m12.83 2.18a2 2 0 0 0-1.66 0L2.6 6.08a1 1 0 0 0 0 1.83l8.58 3.91a2 2 0 0 0 1.66 0l8.58-3.9a1 1 0 0 0 0-1.83Z"/><path d="m22 17.65-9.17 4.16a2 2 0 0 1-1.66 0L2 17.65"/><path d="m22 12.65-9.17 4.16a2 2 0 0 1-1.66 0L2 12.65"/>',
  truck: '<path d="M14 18V6a2 2 0 0 0-2-2H4a2 2 0 0 0-2 2v11a1 1 0 0 0 1 1h2"/><path d="M15 18H9"/><path d="M19 18h2a1 1 0 0 0 1-1v-3.65a1 1 0 0 0-.22-.624l-3.48-4.35A1 1 0 0 0 17.52 8H14"/><circle cx="17" cy="18" r="2"/><circle cx="7" cy="18" r="2"/>',
  chart: '<path d="M3 3v18h18"/><path d="m19 9-5 5-4-4-3 3"/>',
  receipt: '<path d="M4 2v20l2-1 2 1 2-1 2 1 2-1 2 1 2-1 2 1V2l-2 1-2-1-2 1-2-1-2 1-2-1-2 1Z"/><path d="M14 8H8"/><path d="M16 12H8"/><path d="M13 16H8"/>',
  globe: '<circle cx="12" cy="12" r="10"/><path d="M12 2a14.5 14.5 0 0 0 0 20 14.5 14.5 0 0 0 0-20"/><path d="M2 12h20"/>',
  pin: '<path d="M20 10c0 6-8 12-8 12s-8-6-8-12a8 8 0 0 1 16 0Z"/><circle cx="12" cy="10" r="3"/>',
  grid: '<rect x="3" y="3" width="7" height="7"/><rect x="14" y="3" width="7" height="7"/><rect x="14" y="14" width="7" height="7"/><rect x="3" y="14" width="7" height="7"/>',
  lock: '<rect width="18" height="11" x="3" y="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/>',
  search: '<circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/>',
  chevronDown: '<path d="m6 9 6 6 6-6"/>',
  chevronRight: '<path d="m9 18 6-6-6-6"/>',
  chevronLeft: '<path d="m15 18-6-6 6-6"/>',
  menu: '<line x1="4" x2="20" y1="12" y2="12"/><line x1="4" x2="20" y1="6" y2="6"/><line x1="4" x2="20" y1="18" y2="18"/>',
  bell: '<path d="M6 8a6 6 0 0 1 12 0c0 7 3 9 3 9H3s3-2 3-9"/><path d="M10.3 21a1.94 1.94 0 0 0 3.4 0"/>',
  refresh: '<path d="M21 12a9 9 0 1 1-9-9c2.52 0 4.93 1 6.74 2.74L21 8"/><path d="M21 3v5h-5"/>',
  plus: '<path d="M5 12h14"/><path d="M12 5v14"/>',
  close: '<path d="M18 6 6 18"/><path d="m6 6 12 12"/>',
  check: '<path d="M20 6 9 17l-5-5"/>',
  alert: '<path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3Z"/><path d="M12 9v4"/><path d="M12 17h.01"/>',
  logout: '<path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4"/><polyline points="16 17 21 12 16 7"/><line x1="21" x2="9" y1="12" y2="12"/>',
  eye: '<path d="M2 12s3-7 10-7 10 7 10 7-3 7-10 7-10-7-10-7Z"/><circle cx="12" cy="12" r="3"/>',
  filter: '<polygon points="22 3 2 3 10 12.46 10 19 14 21 14 12.46 22 3"/>',
  columns: '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M9 3v18"/><path d="M15 3v18"/>',
  barcode: '<path d="M3 5v14"/><path d="M8 5v14"/><path d="M12 5v14"/><path d="M17 5v14"/><path d="M21 5v14"/>',
  star: '<polygon points="12 2 15.09 8.26 22 9.27 17 14.14 18.18 21.02 12 17.77 5.82 21.02 7 14.14 2 9.27 8.91 8.26 12 2"/>',
  building: '<rect width="16" height="20" x="4" y="2" rx="2"/><path d="M9 22v-4h6v4"/><path d="M8 6h.01"/><path d="M16 6h.01"/><path d="M12 6h.01"/><path d="M12 10h.01"/><path d="M16 10h.01"/><path d="M8 10h.01"/>',
};

export function icon(name, size = 16, cls = '') {
  const body = ICON_PATHS[name] || ICON_PATHS.grid;
  return `<svg class="nx-icon ${cls}" width="${size}" height="${size}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${body}</svg>`;
}

export function esc(str) {
  return String(str ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

export function statusClass(status) {
  const s = String(status || '').toLowerCase();
  if (['available', 'active', 'in transit', 'delivered', 'verified', 'completed', 'normal'].some((k) => s.includes(k))) return 'badge-success';
  if (['expiring', 'low stock', 'partial', 'stale', 'warning', 'in progress', 'pending'].some((k) => s.includes(k))) return 'badge-warning';
  if (['quarantine', 'damaged', 'out of stock', 'error', 'inactive', 'failed', 'critical'].some((k) => s.includes(k))) return 'badge-danger';
  return 'badge-neutral';
}

export function renderBadge(label, variant) {
  return `<span class="nx-badge ${variant || statusClass(label)}">${esc(label)}</span>`;
}

export function showToast(message, type = 'success') {
  let host = document.getElementById('nx-toast-host');
  if (!host) {
    host = document.createElement('div');
    host.id = 'nx-toast-host';
    host.className = 'nx-toast-host';
    host.setAttribute('aria-live', 'polite');
    document.body.appendChild(host);
  }
  const el = document.createElement('div');
  el.className = `nx-toast nx-toast-${type}`;
  el.setAttribute('role', 'status');
  el.innerHTML = `${icon(type === 'error' ? 'alert' : 'check', 16)}<span>${esc(message)}</span>`;
  host.appendChild(el);
  setTimeout(() => {
    el.style.opacity = '0';
    el.style.transform = 'translateY(6px)';
    setTimeout(() => el.remove(), 220);
  }, 3200);
}

/**
 * Accessible Searchable Single-Select / Multi-Select Combobox HTML generator.
 * Hydrated via bindComboboxes(root) after render.
 */
const comboboxRegistry = new Map();

export function renderCombobox({ id, label, value, options, placeholder = 'Select...', multi = false, iconName = '', searchable = true, disabled = false }) {
  comboboxRegistry.set(id, { id, value, options, multi, placeholder, searchable });
  const selectedList = multi
    ? options.filter((o) => Array.isArray(value) && value.includes(o.value))
    : options.filter((o) => o.value === value);

  let displayHtml;
  if (multi) {
    displayHtml = selectedList.length
      ? selectedList.map((o) => `<span class="cb-chip">${esc(o.short || o.label)}</span>`).join('')
      : `<span class="cb-placeholder">${esc(placeholder)}</span>`;
  } else if (selectedList[0]) {
    displayHtml = `<span class="cb-val-main">${esc(selectedList[0].label)}</span>${selectedList[0].meta ? `<span class="cb-val-meta">${esc(selectedList[0].meta)}</span>` : ''}`;
  } else {
    displayHtml = `<span class="cb-placeholder">${esc(placeholder)}</span>`;
  }

  return `
    <div class="nx-combobox" data-cb-id="${esc(id)}">
      <button type="button" class="cb-trigger" id="cb-btn-${esc(id)}" aria-haspopup="listbox" aria-expanded="false" aria-label="${esc(label)}" ${disabled ? 'disabled' : ''}>
        ${iconName ? `<span class="cb-lead">${icon(iconName, 15)}</span>` : ''}
        <span class="cb-value">${displayHtml}</span>
        <span class="cb-caret">${icon('chevronDown', 14)}</span>
      </button>
      <div class="cb-popover" role="listbox" aria-label="${esc(label)}" hidden>
        ${searchable ? `<div class="cb-search-wrap">${icon('search', 14)}<input type="text" class="cb-search" placeholder="Search..." aria-label="Search ${esc(label)}" /></div>` : ''}
        <div class="cb-options"></div>
      </div>
    </div>
  `;
}

export function bindComboboxes(root, onChange) {
  // Close open popovers on outside click
  const closeAll = (exceptEl = null) => {
    document.querySelectorAll('.nx-combobox.is-open').forEach((wrap) => {
      if (wrap === exceptEl) return;
      wrap.classList.remove('is-open');
      const pop = wrap.querySelector('.cb-popover');
      const btn = wrap.querySelector('.cb-trigger');
      if (pop) pop.hidden = true;
      if (btn) btn.setAttribute('aria-expanded', 'false');
    });
  };

  root.querySelectorAll('.nx-combobox').forEach((wrap) => {
    const id = wrap.getAttribute('data-cb-id');
    const cfg = comboboxRegistry.get(id);
    if (!cfg) return;
    const btn = wrap.querySelector('.cb-trigger');
    const pop = wrap.querySelector('.cb-popover');
    const search = wrap.querySelector('.cb-search');
    const list = wrap.querySelector('.cb-options');
    let activeIdx = 0;

    const renderOpts = (q = '') => {
      const needle = q.trim().toLowerCase();
      const filtered = cfg.options.filter((o) =>
        !needle ||
        String(o.label).toLowerCase().includes(needle) ||
        String(o.sublabel || '').toLowerCase().includes(needle) ||
        String(o.value).toLowerCase().includes(needle)
      );
      if (!filtered.length) {
        list.innerHTML = '<div class="cb-empty">No matching options</div>';
        return [];
      }
      activeIdx = Math.min(activeIdx, filtered.length - 1);
      list.innerHTML = filtered.map((o, i) => {
        const isSel = cfg.multi
          ? Array.isArray(cfg.value) && cfg.value.includes(o.value)
          : cfg.value === o.value;
        return `<div class="cb-option ${isSel ? 'is-selected' : ''} ${i === activeIdx ? 'is-active' : ''} ${o.disabled ? 'is-disabled' : ''}"
          role="option" aria-selected="${isSel}" aria-disabled="${Boolean(o.disabled)}" data-val="${esc(o.value)}" data-idx="${i}">
          <span class="cb-opt-text">
            <span class="cb-opt-label">${esc(o.label)}</span>
            ${o.sublabel ? `<span class="cb-opt-sub">${esc(o.sublabel)}</span>` : ''}
          </span>
          ${isSel ? `<span class="cb-check">${icon('check', 14)}</span>` : ''}
        </div>`;
      }).join('');
      return filtered;
    };

    const commit = (val) => {
      if (cfg.multi) {
        const cur = Array.isArray(cfg.value) ? [...cfg.value] : [];
        const next = cur.includes(val) ? cur.filter((v) => v !== val) : [...cur, val];
        cfg.value = next;
        onChange(id, next);
        renderOpts(search?.value || '');
      } else {
        cfg.value = val;
        closeAll();
        btn.focus();
        onChange(id, val);
      }
    };

    const open = () => {
      closeAll(wrap);
      wrap.classList.add('is-open');
      pop.hidden = false;
      btn.setAttribute('aria-expanded', 'true');
      // Viewport-aware placement
      const rect = btn.getBoundingClientRect();
      const spaceBelow = window.innerHeight - rect.bottom;
      pop.classList.toggle('cb-up', spaceBelow < 260 && rect.top > 260);
      renderOpts('');
      if (search) {
        search.value = '';
        setTimeout(() => search.focus(), 10);
      }
    };

    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      if (wrap.classList.contains('is-open')) {
        closeAll();
      } else {
        open();
      }
    });

    btn.addEventListener('keydown', (e) => {
      if (e.key === 'ArrowDown' || e.key === 'Enter' || e.key === ' ') {
        e.preventDefault();
        open();
      }
    });

    pop.addEventListener('click', (e) => {
      e.stopPropagation();
      const opt = e.target.closest('.cb-option');
      if (!opt || opt.classList.contains('is-disabled')) return;
      commit(opt.getAttribute('data-val'));
    });

    const handleKey = (e) => {
      const opts = Array.from(list.querySelectorAll('.cb-option:not(.is-disabled)'));
      if (e.key === 'Escape') {
        e.preventDefault();
        closeAll();
        btn.focus();
      } else if (e.key === 'ArrowDown') {
        e.preventDefault();
        activeIdx = Math.min(opts.length - 1, activeIdx + 1);
        opts.forEach((el, i) => el.classList.toggle('is-active', i === activeIdx));
        opts[activeIdx]?.scrollIntoView({ block: 'nearest' });
      } else if (e.key === 'ArrowUp') {
        e.preventDefault();
        activeIdx = Math.max(0, activeIdx - 1);
        opts.forEach((el, i) => el.classList.toggle('is-active', i === activeIdx));
        opts[activeIdx]?.scrollIntoView({ block: 'nearest' });
      } else if (e.key === 'Enter' && opts[activeIdx]) {
        e.preventDefault();
        commit(opts[activeIdx].getAttribute('data-val'));
      }
    };

    if (search) {
      search.addEventListener('input', () => { activeIdx = 0; renderOpts(search.value); });
      search.addEventListener('keydown', handleKey);
    }
    pop.addEventListener('keydown', handleKey);
  });

  if (!window.__nxCbOutsideBound) {
    window.__nxCbOutsideBound = true;
    document.addEventListener('click', () => {
      document.querySelectorAll('.nx-combobox.is-open').forEach((wrap) => {
        wrap.classList.remove('is-open');
        const pop = wrap.querySelector('.cb-popover');
        const btn = wrap.querySelector('.cb-trigger');
        if (pop) pop.hidden = true;
        if (btn) btn.setAttribute('aria-expanded', 'false');
      });
    });
  }
}

/**
 * Responsive SVG Grouped Bar Chart for Hourly Throughput.
 */
export function renderThroughputChart(data, { title = 'Hourly Throughput', empty = false, zero = false } = {}) {
  if (empty) {
    return `<div class="chart-empty">${icon('chart', 22)}<span>No snapshot available to render hourly throughput.</span></div>`;
  }
  const w = 640;
  const h = 210;
  const padL = 38;
  const padB = 28;
  const padT = 16;
  const padR = 12;
  const plotW = w - padL - padR;
  const plotH = h - padT - padB;
  const maxV = zero ? 10 : Math.max(...data.flatMap((d) => [d.inbound, d.picking, d.packed]), 10);
  const yTicks = [0, Math.round(maxV / 2), maxV];
  const groupW = plotW / data.length;
  const barW = Math.min(14, Math.max(8, (groupW - 18) / 3));

  const grid = yTicks.map((tv) => {
    const y = padT + plotH - (tv / maxV) * plotH;
    return `<line x1="${padL}" y1="${y}" x2="${w - padR}" y2="${y}" class="chart-grid" />
            <text x="${padL - 8}" y="${y + 4}" text-anchor="end" class="chart-axis">${tv}</text>`;
  }).join('');

  const bars = data.map((d, i) => {
    const gx = padL + i * groupW + (groupW - barW * 3 - 4) / 2;
    const vals = zero ? [0, 0, 0] : [d.inbound, d.picking, d.packed];
    const cls = ['bar-inbound', 'bar-picking', 'bar-packed'];
    const labels = ['Inbound', 'Picking', 'Packed'];
    return vals.map((v, bi) => {
      const bh = Math.max(zero ? 1 : 2, (v / maxV) * plotH);
      const bx = gx + bi * (barW + 2);
      const by = padT + plotH - bh;
      return `<rect x="${bx.toFixed(1)}" y="${by.toFixed(1)}" width="${barW}" height="${bh.toFixed(1)}" rx="2" class="${cls[bi]}" data-tip="${esc(`${d.hour} · ${labels[bi]}: ${v} units`)}"></rect>`;
    }).join('') + `<text x="${padL + i * groupW + groupW / 2}" y="${h - 8}" text-anchor="middle" class="chart-axis">${d.hour}</text>`;
  }).join('');

  return `
    <div class="nx-chart-wrap" role="img" aria-label="${esc(title)} bar chart">
      <svg viewBox="0 0 ${w} ${h}" class="nx-svg-chart">${grid}${bars}</svg>
      <div class="chart-legend">
        <span><i class="leg-dot bar-inbound"></i>Inbound</span>
        <span><i class="leg-dot bar-picking"></i>Picking</span>
        <span><i class="leg-dot bar-packed"></i>Packed</span>
      </div>
      <div class="chart-tooltip" hidden></div>
    </div>
  `;
}

export function renderCategoryChart(rows) {
  const maxTurn = Math.max(...rows.map((r) => r.turnDays), 1);
  return `
    <div class="cat-bars" role="img" aria-label="Inventory turn days by category">
      ${rows.map((r) => `
        <div class="cat-bar-row">
          <div class="cat-bar-label">
            <span>${esc(r.category)}</span>
            <span class="tabular-nums">${r.turnDays.toFixed(1)} d · ${r.slaPct.toFixed(1)}% SLA</span>
          </div>
          <div class="cat-bar-track">
            <div class="cat-bar-fill" style="width:${Math.round((r.turnDays / maxTurn) * 100)}%"></div>
          </div>
        </div>
      `).join('')}
    </div>
  `;
}

export function bindChartTooltips(root) {
  root.querySelectorAll('.nx-chart-wrap').forEach((wrap) => {
    const tip = wrap.querySelector('.chart-tooltip');
    if (!tip) return;
    wrap.querySelectorAll('[data-tip]').forEach((el) => {
      el.addEventListener('mouseenter', (e) => {
        tip.textContent = el.getAttribute('data-tip');
        tip.hidden = false;
        const wr = wrap.getBoundingClientRect();
        const er = el.getBoundingClientRect();
        tip.style.left = `${Math.min(wr.width - 140, Math.max(8, er.left - wr.left + er.width / 2 - 60))}px`;
        tip.style.top = `${Math.max(4, er.top - wr.top - 30)}px`;
      });
      el.addEventListener('mouseleave', () => { tip.hidden = true; });
    });
  });
}

/**
 * Accessible Modal & Drawer Manager with Escape key and focus restoration.
 */
let lastTriggerEl = null;

export function openOverlay({ title, subtitle = '', bodyHtml, footerHtml = '', variant = 'modal', onBind }) {
  closeOverlay();
  lastTriggerEl = document.activeElement;
  const host = document.createElement('div');
  host.id = 'nx-overlay-host';
  host.className = `nx-overlay-backdrop ${variant === 'drawer' ? 'is-drawer' : 'is-modal'}`;
  host.innerHTML = `
    <div class="nx-overlay-panel" role="dialog" aria-modal="true" aria-labelledby="nx-overlay-title" tabindex="-1">
      <div class="nx-overlay-head">
        <div>
          <h2 id="nx-overlay-title">${esc(title)}</h2>
          ${subtitle ? `<p class="nx-overlay-sub">${esc(subtitle)}</p>` : ''}
        </div>
        <button type="button" class="nx-icon-btn" data-close-overlay aria-label="Close dialog">${icon('close', 18)}</button>
      </div>
      <div class="nx-overlay-body">${bodyHtml}</div>
      ${footerHtml ? `<div class="nx-overlay-foot">${footerHtml}</div>` : ''}
    </div>
  `;
  document.body.appendChild(host);
  const panel = host.querySelector('.nx-overlay-panel');
  host.addEventListener('click', (e) => {
    if (e.target === host || e.target.closest('[data-close-overlay]')) {
      closeOverlay();
    }
  });
  host.__escHandler = (e) => {
    if (e.key === 'Escape') closeOverlay();
  };
  document.addEventListener('keydown', host.__escHandler);
  if (onBind) onBind(panel, closeOverlay);
  const firstFocusable = panel.querySelector('input, button:not([data-close-overlay]), select, textarea');
  setTimeout(() => (firstFocusable || panel).focus(), 10);
}

export function closeOverlay() {
  const host = document.getElementById('nx-overlay-host');
  if (!host) return;
  if (host.__escHandler) document.removeEventListener('keydown', host.__escHandler);
  host.remove();
  if (lastTriggerEl && typeof lastTriggerEl.focus === 'function') {
    lastTriggerEl.focus();
  }
  lastTriggerEl = null;
}
