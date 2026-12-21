/**
 * Concept D — Upgraded Accessible UI Primitives
 * Fixes combobox keyboard event bubbling (1 keypress = 1 action via stopPropagation).
 * Adds Actual-vs-Planned SVG chart (no currency badge on physical throughput!), tooltips & legend toggles.
 */

const ICONS = {
  dashboard: '<rect x="3" y="3" width="7" height="7" rx="1"/><rect x="14" y="3" width="7" height="7" rx="1"/><rect x="14" y="14" width="7" height="7" rx="1"/><rect x="3" y="14" width="7" height="7" rx="1"/>',
  inbound: '<path d="M12 3v12m0 0-4-4m4 4 4-4"/><path d="M4 17v2a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-2"/>',
  boxes: '<path d="m7.5 4.27 9 5.15"/><path d="M21 8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16Z"/><path d="m3.3 7 8.7 5 8.7-5"/><path d="M12 22V12"/>',
  move: '<path d="m18 8 4 4-4 4"/><path d="M2 12h20"/>',
  send: '<path d="m22 2-7 20-4-9-9-4Z"/><path d="M22 2 11 13"/>',
  truck: '<path d="M14 18V6a2 2 0 0 0-2-2H4a2 2 0 0 0-2 2v11a1 1 0 0 0 1 1h2"/><path d="M15 18H9"/><path d="M19 18h2a1 1 0 0 0 1-1v-3.65a1 1 0 0 0-.22-.624l-3.48-4.35A1 1 0 0 0 17.52 8H14"/><circle cx="17" cy="18" r="2"/><circle cx="7" cy="18" r="2"/>',
  chart: '<path d="M3 3v18h18"/><path d="m19 9-5 5-4-4-3 3"/>',
  receipt: '<path d="M4 2v20l2-1 2 1 2-1 2 1 2-1 2 1 2-1 2 1V2l-2 1-2-1-2 1-2-1-2 1-2-1-2 1Z"/><path d="M14 8H8"/><path d="M16 12H8"/>',
  globe: '<circle cx="12" cy="12" r="10"/><path d="M12 2a14.5 14.5 0 0 0 0 20 14.5 14.5 0 0 0 0-20"/><path d="M2 12h20"/>',
  pin: '<path d="M20 10c0 6-8 12-8 12s-8-6-8-12a8 8 0 0 1 16 0Z"/><circle cx="12" cy="10" r="3"/>',
  grid: '<rect x="3" y="3" width="7" height="7"/><rect x="14" y="3" width="7" height="7"/><rect x="14" y="14" width="7" height="7"/><rect x="3" y="14" width="7" height="7"/>',
  lock: '<rect width="18" height="11" x="3" y="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/>',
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
  columns: '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M9 3v18"/><path d="M15 3v18"/>',
  barcode: '<path d="M3 5v14"/><path d="M8 5v14"/><path d="M12 5v14"/><path d="M17 5v14"/><path d="M21 5v14"/>',
  building: '<rect width="16" height="20" x="4" y="2" rx="2"/><path d="M9 22v-4h6v4"/><path d="M8 6h.01"/><path d="M16 6h.01"/><path d="M12 6h.01"/><path d="M12 10h.01"/><path d="M16 10h.01"/><path d="M8 10h.01"/>',
  more: '<circle cx="12" cy="12" r="1"/><circle cx="19" cy="12" r="1"/><circle cx="5" cy="12" r="1"/>',
  sliders: '<line x1="4" x2="4" y1="21" y2="14"/><line x1="4" x2="4" y1="10" y2="3"/><line x1="12" x2="12" y1="21" y2="12"/><line x1="12" x2="12" y1="8" y2="3"/><line x1="20" x2="20" y1="21" y2="16"/><line x1="20" x2="20" y1="12" y2="3"/>',
  table: '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M3 9h18"/><path d="M3 15h18"/><path d="M9 3v18"/>',
  calendar: '<rect width="18" height="18" x="3" y="4" rx="2"/><line x1="16" x2="16" y1="2" y2="6"/><line x1="8" x2="8" y1="2" y2="6"/><line x1="3" x2="21" y1="10" y2="10"/>',
};

export function icon(name, size = 16, cls = '') {
  return `<svg class="d-ico ${cls}" width="${size}" height="${size}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${ICONS[name] || ICONS.grid}</svg>`;
}

export function esc(v) {
  return String(v ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
}

export function badge(text, tone) {
  let cls = tone;
  if (!cls) {
    const s = String(text || '').toLowerCase();
    cls = ['available', 'active', 'normal', 'completed', 'in transit'].some((k) => s.includes(k)) ? 'success'
      : ['expiring', 'low stock', 'attention', 'high', 'warning', 'partial', 'stale', 'in progress', 'medium'].some((k) => s.includes(k)) ? 'warning'
      : ['quarantine', 'damaged', 'out of stock', 'critical', 'bottleneck', 'inactive', 'error'].some((k) => s.includes(k)) ? 'danger'
      : 'neutral';
  }
  return `<span class="d-badge d-badge-${cls}"><i class="d-dot" aria-hidden="true"></i>${esc(text)}</span>`;
}

export function toast(msg, type = 'success') {
  let host = document.getElementById('d-toast-host');
  if (!host) {
    host = document.createElement('div');
    host.id = 'd-toast-host';
    host.className = 'd-toast-host';
    host.setAttribute('aria-live', 'polite');
    document.body.appendChild(host);
  }
  const el = document.createElement('div');
  el.className = `d-toast d-toast-${type}`;
  el.setAttribute('role', 'status');
  el.innerHTML = `${icon(type === 'error' ? 'alert' : 'check', 15)}<span>${esc(msg)}</span>`;
  host.appendChild(el);
  setTimeout(() => { el.style.opacity = '0'; setTimeout(() => el.remove(), 220); }, 3200);
}

/* ===== FIXED SINGLE-STEP COMBOBOX (NO EVENT BUBBLING DOUBLE-MOVE!) ===== */
const cbStore = new Map();

export function combobox({ id, label, value, options, placeholder = 'Select…', multi = false, iconName = '', searchable = true, disabled = false }) {
  cbStore.set(id, { id, value, options, multi, searchable });
  const sel = multi
    ? options.filter((o) => Array.isArray(value) && value.includes(o.value))
    : options.filter((o) => o.value === value);

  let valHtml = `<span class="d-cb-ph">${esc(placeholder)}</span>`;
  if (multi && sel.length) {
    valHtml = sel.map((o) => `<span class="d-cb-chip">${esc(o.short || o.label)}</span>`).join('');
  } else if (!multi && sel[0]) {
    valHtml = `<span class="d-cb-main">${esc(sel[0].label)}</span>${sel[0].meta ? `<span class="d-cb-meta">${esc(sel[0].meta)}</span>` : ''}`;
  }

  return `<div class="d-cb" data-cb="${esc(id)}">
    <button type="button" class="d-cb-btn" id="dcb-${esc(id)}" aria-haspopup="listbox" aria-expanded="false" aria-label="${esc(label)}" ${disabled ? 'disabled' : ''}>
      ${iconName ? `<span class="d-cb-ico">${icon(iconName, 14)}</span>` : ''}
      <span class="d-cb-val">${valHtml}</span>
      <span class="d-cb-caret">${icon('chevronDown', 13)}</span>
    </button>
    <div class="d-cb-pop" role="listbox" aria-label="${esc(label)}" id="dcb-list-${esc(id)}" hidden>
      ${searchable ? `<div class="d-cb-search-row">${icon('search', 13)}<input type="text" class="d-cb-search" placeholder="Type to filter…" aria-label="Filter ${esc(label)}" autocomplete="off" /></div>` : ''}
      <div class="d-cb-opts"></div>
    </div>
  </div>`;
}

export function bindComboboxes(root, onChange) {
  const closeAll = (except = null) => {
    document.querySelectorAll('.d-cb.is-open').forEach((w) => {
      if (w === except) return;
      w.classList.remove('is-open');
      w.querySelector('.d-cb-pop').hidden = true;
      w.querySelector('.d-cb-btn').setAttribute('aria-expanded', 'false');
    });
  };

  root.querySelectorAll('.d-cb').forEach((wrap) => {
    const id = wrap.dataset.cb;
    const cfg = cbStore.get(id);
    if (!cfg) return;
    const btn = wrap.querySelector('.d-cb-btn');
    const pop = wrap.querySelector('.d-cb-pop');
    const search = wrap.querySelector('.d-cb-search');
    const list = wrap.querySelector('.d-cb-opts');
    let activeIdx = 0;

    const getVisibleOpts = () => Array.from(list.querySelectorAll('.d-cb-opt:not(.is-disabled)'));

    const updateActive = () => {
      const opts = getVisibleOpts();
      if (!opts.length) return;
      activeIdx = Math.max(0, Math.min(activeIdx, opts.length - 1));
      opts.forEach((o, i) => {
        const isAct = i === activeIdx;
        o.classList.toggle('is-active', isAct);
        if (isAct) {
          o.scrollIntoView({ block: 'nearest' });
          if (search) search.setAttribute('aria-activedescendant', o.id);
        }
      });
    };

    const draw = (q = '') => {
      const n = q.trim().toLowerCase();
      const filtered = cfg.options.filter((o) =>
        !n || `${o.label} ${o.sublabel || ''} ${o.value}`.toLowerCase().includes(n)
      );
      if (!filtered.length) {
        list.innerHTML = '<div class="d-cb-empty">No matching results</div>';
        return;
      }
      activeIdx = Math.max(0, filtered.findIndex((o) => (!cfg.multi ? o.value === cfg.value : false)));
      list.innerHTML = filtered.map((o, i) => {
        const isSel = cfg.multi ? Array.isArray(cfg.value) && cfg.value.includes(o.value) : cfg.value === o.value;
        return `<div class="d-cb-opt ${isSel ? 'is-sel' : ''} ${i === activeIdx ? 'is-active' : ''} ${o.disabled ? 'is-disabled' : ''}"
          id="dcb-opt-${esc(id)}-${i}" role="option" aria-selected="${isSel}" data-val="${esc(o.value)}">
          <div class="d-cb-opt-txt">
            <span class="d-cb-opt-lbl">${esc(o.label)}</span>
            ${o.sublabel ? `<span class="d-cb-opt-sub">${esc(o.sublabel)}</span>` : ''}
          </div>
          ${isSel ? `<span class="d-cb-chk">${icon('check', 13)}</span>` : ''}
        </div>`;
      }).join('');
      updateActive();
    };

    const commit = (val) => {
      if (cfg.multi) {
        const cur = Array.isArray(cfg.value) ? [...cfg.value] : [];
        cfg.value = cur.includes(val) ? cur.filter((x) => x !== val) : [...cur, val];
        draw(search?.value || '');
        onChange(id, cfg.value);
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
      const r = btn.getBoundingClientRect();
      pop.classList.toggle('is-up', window.innerHeight - r.bottom < 250 && r.top > 250);
      draw('');
      if (search) { search.value = ''; search.focus(); }
      else { pop.focus(); }
    };

    // Single authoritative keydown handler — stopPropagation prevents double-move bubbling!
    const handleKey = (e) => {
      const opts = getVisibleOpts();
      if (e.key === 'Escape') {
        e.preventDefault(); e.stopPropagation();
        closeAll(); btn.focus();
      } else if (e.key === 'ArrowDown') {
        e.preventDefault(); e.stopPropagation();
        if (opts.length) { activeIdx = Math.min(opts.length - 1, activeIdx + 1); updateActive(); }
      } else if (e.key === 'ArrowUp') {
        e.preventDefault(); e.stopPropagation();
        if (opts.length) { activeIdx = Math.max(0, activeIdx - 1); updateActive(); }
      } else if (e.key === 'Home') {
        e.preventDefault(); e.stopPropagation();
        activeIdx = 0; updateActive();
      } else if (e.key === 'End') {
        e.preventDefault(); e.stopPropagation();
        activeIdx = Math.max(0, opts.length - 1); updateActive();
      } else if (e.key === 'Enter' && opts[activeIdx]) {
        e.preventDefault(); e.stopPropagation();
        commit(opts[activeIdx].dataset.val);
      }
    };

    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      wrap.classList.contains('is-open') ? closeAll() : open();
    });
    btn.addEventListener('keydown', (e) => {
      if (wrap.classList.contains('is-open')) { handleKey(e); return; }
      if (e.key === 'ArrowDown' || e.key === 'Enter' || e.key === ' ') {
        e.preventDefault(); e.stopPropagation(); open();
      }
    });
    pop.addEventListener('click', (e) => {
      e.stopPropagation();
      const opt = e.target.closest('.d-cb-opt');
      if (opt && !opt.classList.contains('is-disabled')) commit(opt.dataset.val);
    });
    if (search) {
      search.addEventListener('input', () => { activeIdx = 0; draw(search.value); });
      search.addEventListener('keydown', handleKey);
    } else {
      pop.setAttribute('tabindex', '-1');
      pop.addEventListener('keydown', handleKey);
    }
  });

  if (!window.__dcbOut) {
    window.__dcbOut = true;
    document.addEventListener('click', () => {
      document.querySelectorAll('.d-cb.is-open').forEach((w) => {
        w.classList.remove('is-open');
        w.querySelector('.d-cb-pop').hidden = true;
        w.querySelector('.d-cb-btn').setAttribute('aria-expanded', 'false');
      });
    });
  }
}

/* ===== UPGRADED ACTUAL-VS-PLANNED THROUGHPUT CHART (ZERO CURRENCY BADGE!) ===== */
export function renderThroughputChart(rows, { empty = false, zero = false, showTarget = true } = {}) {
  if (empty) {
    return `<div class="d-chart-empty">${icon('chart', 22)}<span>Snapshot unavailable — physical throughput chart suppressed to avoid showing fabricated zeros.</span></div>`;
  }
  const W = 680, H = 228, padL = 42, padR = 16, padT = 16, padB = 30;
  const pW = W - padL - padR, pH = H - padT - padB;
  const maxVal = zero ? 10 : Math.ceil(Math.max(...rows.flatMap((r) => [r.actual, r.planned])) * 1.15 / 10) * 10;
  const ticks = [0, Math.round(maxVal * 0.5), maxVal];
  const stepX = pW / rows.length;
  const barW = Math.min(28, Math.max(14, stepX * 0.36));

  const grid = ticks.map((t) => {
    const y = padT + pH - (t / maxVal) * pH;
    return `<line x1="${padL}" y1="${y}" x2="${W - padR}" y2="${y}" class="d-grid-line"/>
            <text x="${padL - 8}" y="${y + 4}" text-anchor="end" class="d-axis-txt">${t}</text>`;
  }).join('');

  const cols = rows.map((r, i) => {
    const cx = padL + i * stepX + stepX / 2;
    const act = zero ? 0 : r.actual;
    const bh = Math.max(zero ? 2 : 4, (act / maxVal) * pH);
    const y = padT + pH - bh;
    const tip = `${r.hour} · Actual: ${act} units/hr · Planned: ${zero ? 0 : r.planned} units/hr`;
    return `<rect x="${(cx - barW / 2).toFixed(1)}" y="${y.toFixed(1)}" width="${barW}" height="${bh.toFixed(1)}" rx="3" class="d-bar-actual" data-dtip="${esc(tip)}"/>
            <text x="${cx.toFixed(1)}" y="${H - 8}" text-anchor="middle" class="d-axis-txt">${esc(r.hour)}</text>`;
  }).join('');

  let targetLine = '';
  if (showTarget && !zero) {
    const pts = rows.map((r, i) => {
      const cx = padL + i * stepX + stepX / 2;
      const y = padT + pH - (r.planned / maxVal) * pH;
      return `${cx.toFixed(1)},${y.toFixed(1)}`;
    }).join(' ');
    const dots = rows.map((r, i) => {
      const cx = padL + i * stepX + stepX / 2;
      const y = padT + pH - (r.planned / maxVal) * pH;
      return `<circle cx="${cx.toFixed(1)}" cy="${y.toFixed(1)}" r="3.5" class="d-target-dot" data-dtip="${esc(`${r.hour} · Planned target: ${r.planned} units/hr`)}"/>`;
    }).join('');
    targetLine = `<polyline points="${pts}" class="d-target-line" fill="none"/>${dots}`;
  }

  return `<div class="d-chart-wrap" role="img" aria-label="Hourly physical throughput actual versus planned target in units per hour">
    <svg viewBox="0 0 ${W} ${H}" class="d-svg">${grid}${cols}${targetLine}</svg>
    <div class="d-tip" hidden></div>
  </div>`;
}

export function bindChartTooltips(root) {
  root.querySelectorAll('.d-chart-wrap').forEach((w) => {
    const tip = w.querySelector('.d-tip');
    if (!tip) return;
    w.querySelectorAll('[data-dtip]').forEach((el) => {
      el.addEventListener('mouseenter', () => {
        tip.textContent = el.dataset.dtip;
        tip.hidden = false;
        const wr = w.getBoundingClientRect();
        const er = el.getBoundingClientRect();
        tip.style.left = `${Math.max(8, Math.min(wr.width - 200, er.left - wr.left + er.width / 2 - 90))}px`;
        tip.style.top = `${Math.max(4, er.top - wr.top - 32)}px`;
      });
      el.addEventListener('mouseleave', () => { tip.hidden = true; });
    });
  });
}

/* ===== ACCESSIBLE MODAL / DRAWER WITH FOCUS RESTORATION ===== */
let lastFocus = null;
export function openOverlay({ title, subtitle = '', bodyHtml, footerHtml = '', variant = 'modal', onBind }) {
  closeOverlay();
  lastFocus = document.activeElement;
  const host = document.createElement('div');
  host.id = 'd-overlay';
  host.className = `d-ov-bg ${variant === 'drawer' ? 'is-drawer' : 'is-modal'}`;
  host.innerHTML = `<div class="d-ov-panel" role="dialog" aria-modal="true" aria-labelledby="d-ov-title" tabindex="-1">
    <div class="d-ov-head">
      <div><h2 id="d-ov-title">${esc(title)}</h2>${subtitle ? `<p class="d-muted">${esc(subtitle)}</p>` : ''}</div>
      <button type="button" class="d-icon-btn" data-ov-close aria-label="Close dialog">${icon('close', 18)}</button>
    </div>
    <div class="d-ov-body">${bodyHtml}</div>
    ${footerHtml ? `<div class="d-ov-foot">${footerHtml}</div>` : ''}
  </div>`;
  document.body.appendChild(host);
  const panel = host.querySelector('.d-ov-panel');
  host.addEventListener('click', (e) => { if (e.target === host || e.target.closest('[data-ov-close]')) closeOverlay(); });
  host.__esc = (e) => { if (e.key === 'Escape') { e.preventDefault(); closeOverlay(); } };
  document.addEventListener('keydown', host.__esc);
  if (onBind) onBind(panel, closeOverlay);
  const f = panel.querySelector('input, button:not([data-ov-close]), select, textarea');
  setTimeout(() => (f || panel).focus(), 10);
}

export function closeOverlay() {
  const host = document.getElementById('d-overlay');
  if (!host) return;
  document.removeEventListener('keydown', host.__esc);
  host.remove();
  if (lastFocus?.focus) lastFocus.focus();
  lastFocus = null;
}
