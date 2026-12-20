/**
 * Nexus3PL Phase 7.7.4 Concept Shell & Interactive Controller.
 * Shared behavior powering Concept A, Concept B, and Concept C identically.
 */
import { WAREHOUSES, NAV_GROUPS, NOTIFICATIONS, CLIENTS, LOCATION_HIERARCHY } from './data.js';
import { createStore } from './store.js';
import {
  icon, esc, renderBadge, renderCombobox, bindComboboxes,
  bindChartTooltips, openOverlay, showToast,
} from './components.js';
import {
  renderLoginScreen, renderDashboardScreen, renderInventoryScreen,
  getFilteredInventory, renderMasterScreen, renderReceivingScreen,
  renderAnalyticsScreen, renderTrackingScreen, renderComponentsScreen,
  renderPreviewScreen,
} from './screens.js';

export function bootConcept({ conceptId, conceptName, sidebarDark = false }) {
  const store = createStore(conceptId);
  const root = document.getElementById('app');

  // Allow query params from comparison launcher (?screen=inventory&state=unavailable)
  const params = new URLSearchParams(window.location.search);
  const qScreen = params.get('screen') || window.location.hash.replace(/^#/, '');
  const qState = params.get('state');
  const qReset = params.get('reset');
  if (qReset === '1') store.reset();
  if (qScreen) store.set({ screen: qScreen, authenticated: qScreen !== 'login' });
  if (qState) store.set({ dashboardState: qState });

  let mobileNavOpen = false;
  let navFilter = '';

  function navigate(route) {
    mobileNavOpen = false;
    const isLogin = route === 'login';
    store.set((s) => ({
      ...s,
      screen: route,
      authenticated: !isLogin,
      recents: !isLogin && !route.startsWith('preview:') ? [route, ...s.recents.filter((x) => x !== route)].slice(0, 4) : s.recents,
    }));
    window.history.replaceState(null, '', `#${route}`);
    window.scrollTo({ top: 0 });
  }

  function renderNavHtml(state) {
    const needle = navFilter.trim().toLowerCase();
    const markSrc = sidebarDark ? '../assets/nexus-mark-light.svg' : '../assets/nexus-mark.svg';
    return `
      <aside class="nx-sidebar ${state.sidebarCollapsed ? 'is-collapsed' : ''} ${mobileNavOpen ? 'is-mobile-open' : ''}" aria-label="Primary navigation">
        <div class="sb-head">
          <a href="#dashboard" class="sb-brand" data-nav="dashboard">
            <img src="${markSrc}" alt="Nexus3PL" width="28" height="28" />
            <span class="sb-brand-text"><strong>Nexus3PL</strong><small>Enterprise WMS</small></span>
          </a>
          <button type="button" class="nx-icon-btn sb-collapse-btn" id="sb-collapse-btn" aria-label="${state.sidebarCollapsed ? 'Expand sidebar' : 'Collapse sidebar'}">
            ${icon(state.sidebarCollapsed ? 'chevronRight' : 'chevronLeft', 16)}
          </button>
          <button type="button" class="nx-icon-btn sb-mobile-close" id="sb-mobile-close" aria-label="Close navigation">
            ${icon('close', 18)}
          </button>
        </div>

        <div class="sb-search-wrap">
          ${icon('search', 14)}
          <input type="text" class="sb-search" id="sb-search-input" value="${esc(navFilter)}" placeholder="Filter menu…" aria-label="Filter navigation menu" />
        </div>

        <nav class="sb-nav">
          ${NAV_GROUPS.map((g) => {
            const visibleItems = g.items.filter((it) => !needle || it.label.toLowerCase().includes(needle));
            if (!visibleItems.length) return '';
            const isOpen = needle ? true : (state.openGroups[g.id] ?? g.defaultOpen);
            return `
              <div class="sb-group">
                <button type="button" class="sb-group-head" data-group-toggle="${g.id}" aria-expanded="${isOpen}">
                  <span class="sb-group-label">${esc(g.label)}</span>
                  ${icon(isOpen ? 'chevronDown' : 'chevronRight', 13, 'sb-group-chev')}
                </button>
                <div class="sb-group-items" ${isOpen ? '' : 'hidden'}>
                  ${visibleItems.map((it) => {
                    const active = state.screen === it.route;
                    return `<a href="#${esc(it.route)}" class="sb-link ${active ? 'is-active' : ''}" data-nav="${esc(it.route)}" title="${esc(it.label)}" ${active ? 'aria-current="page"' : ''}>
                      ${icon(it.icon, 16)}
                      <span class="sb-link-label">${esc(it.label)}</span>
                      ${it.badge ? `<span class="sb-badge">${esc(it.badge)}</span>` : ''}
                    </a>`;
                  }).join('')}
                </div>
              </div>
            `;
          }).join('')}
        </nav>

        <div class="sb-foot">
          <button type="button" class="sb-foot-btn" id="sb-reset-btn" title="Reset demo data">${icon('refresh', 14)}<span>Reset demo data</span></button>
          <a href="../index.html" class="sb-foot-btn" title="Back to comparison launcher">${icon('grid', 14)}<span>Compare concepts</span></a>
        </div>
      </aside>
      ${mobileNavOpen ? '<div class="mobile-nav-backdrop" id="mobile-nav-backdrop"></div>' : ''}
    `;
  }

  function breadcrumbFor(screen) {
    if (screen === 'dashboard') return 'Overview / Control Tower';
    if (screen === 'inventory') return 'Warehouse Operations / Inventory Balances';
    if (screen === 'receiving') return 'Warehouse Operations / Inbound & Receiving';
    if (screen === 'master') return 'Master Data / Country & Currency Master';
    if (screen === 'analytics') return 'Analytics & Finance / Inventory & SLA Analytics';
    if (screen === 'tracking') return 'Outbound & Transport / Public Tracking';
    if (screen === 'components') return 'Design System / Component Showcase';
    if (screen.startsWith('preview:')) return `Preview / ${screen.slice(8)}`;
    return 'Nexus3PL';
  }

  function renderMain(state) {
    if (state.screen === 'dashboard') return renderDashboardScreen(state, conceptId);
    if (state.screen === 'inventory') return renderInventoryScreen(state, conceptId);
    if (state.screen === 'master') return renderMasterScreen(state, conceptId);
    if (state.screen === 'receiving') return renderReceivingScreen(state, conceptId);
    if (state.screen === 'analytics') return renderAnalyticsScreen(state, conceptId);
    if (state.screen === 'tracking') return renderTrackingScreen(state, conceptId);
    if (state.screen === 'components') return renderComponentsScreen(state, conceptId);
    if (state.screen.startsWith('preview:')) return renderPreviewScreen(state.screen.slice(8));
    return renderDashboardScreen(state, conceptId);
  }

  function openCommandPalette() {
    const allItems = NAV_GROUPS.flatMap((g) => g.items.map((it) => ({ ...it, group: g.label })));
    openOverlay({
      title: 'Quick jump',
      subtitle: 'Search any module or screen (Ctrl+K)',
      bodyHtml: `
        <div class="nx-search-wrap" style="margin-bottom:10px">
          ${icon('search', 15)}
          <input type="text" class="nx-input" id="cmd-search" placeholder="Type a screen name…" aria-label="Search commands" />
        </div>
        <div id="cmd-list" class="cmd-list"></div>
      `,
      onBind(panel, close) {
        const inp = panel.querySelector('#cmd-search');
        const list = panel.querySelector('#cmd-list');
        const draw = (q = '') => {
          const n = q.trim().toLowerCase();
          const items = allItems.filter((it) => !n || `${it.label} ${it.group}`.toLowerCase().includes(n));
          list.innerHTML = items.map((it) => `
            <button type="button" class="cmd-item" data-cmd-route="${esc(it.route)}">
              <span class="flex-row">${icon(it.icon, 15)}<strong>${esc(it.label)}</strong></span>
              <span class="muted">${esc(it.group)}</span>
            </button>
          `).join('') || '<div class="cb-empty">No matching commands</div>';
        };
        draw('');
        inp.addEventListener('input', () => draw(inp.value));
        list.addEventListener('click', (e) => {
          const btn = e.target.closest('[data-cmd-route]');
          if (!btn) return;
          close();
          navigate(btn.getAttribute('data-cmd-route'));
        });
      },
    });
  }

  function openCountryFormModal(mode, country = null) {
    const isRead = mode === 'view';
    const isNew = mode === 'new';
    let dirty = false;
    openOverlay({
      title: isNew ? 'New country profile' : isRead ? `Inspect ${country.name}` : `Edit ${country.name}`,
      subtitle: isRead ? 'Read-only authoritative jurisdiction metadata' : 'Prototype in-memory record — no production database changes.',
      bodyHtml: `
        <form id="mdm-form" class="form-grid-2" novalidate>
          <div class="nx-field"><label for="mf-iso2">ISO Alpha-2<span class="nx-req">*</span></label><input id="mf-iso2" class="nx-input mono" maxlength="2" value="${esc(country?.iso2 || '')}" ${isRead || !isNew ? 'readonly' : ''} placeholder="e.g. TH" /><span class="nx-field-err" id="err-iso2" hidden></span></div>
          <div class="nx-field"><label for="mf-iso3">ISO Alpha-3<span class="nx-req">*</span></label><input id="mf-iso3" class="nx-input mono" maxlength="3" value="${esc(country?.iso3 || '')}" ${isRead ? 'readonly' : ''} placeholder="e.g. THA" /><span class="nx-field-err" id="err-iso3" hidden></span></div>
          <div class="nx-field"><label for="mf-name">Country name<span class="nx-req">*</span></label><input id="mf-name" class="nx-input" value="${esc(country?.name || '')}" ${isRead ? 'readonly' : ''} placeholder="e.g. Thailand" /><span class="nx-field-err" id="err-name" hidden></span></div>
          <div class="nx-field"><label for="mf-curr">Currency (ISO-4217)<span class="nx-req">*</span></label><input id="mf-curr" class="nx-input mono" maxlength="3" value="${esc(country?.currency || '')}" ${isRead ? 'readonly' : ''} placeholder="e.g. THB" /><span class="nx-field-err" id="err-curr" hidden></span></div>
          <div class="nx-field"><label for="mf-tz">IANA timezone<span class="nx-req">*</span></label><input id="mf-tz" class="nx-input mono" value="${esc(country?.timezone || '')}" ${isRead ? 'readonly' : ''} placeholder="e.g. Asia/Bangkok" /></div>
          <div class="nx-field"><label for="mf-vat">VAT / Tax label</label><input id="mf-vat" class="nx-input" value="${esc(country?.vatRate || '')}" ${isRead ? 'readonly' : ''} placeholder="e.g. 7% VAT" /></div>
        </form>
      `,
      footerHtml: isRead
        ? `<button type="button" class="nx-btn nx-btn-secondary" data-close-overlay>Close</button>`
        : `<button type="button" class="nx-btn nx-btn-secondary" id="mdm-cancel-btn">Cancel</button><button type="button" class="nx-btn nx-btn-primary" id="mdm-save-btn">Save changes</button>`,
      onBind(panel, close) {
        if (isRead) return;
        const form = panel.querySelector('#mdm-form');
        form.addEventListener('input', () => { dirty = true; });
        panel.querySelector('#mdm-cancel-btn').addEventListener('click', () => {
          if (dirty && !window.confirm('Discard unsaved changes?')) return;
          close();
        });
        panel.querySelector('#mdm-save-btn').addEventListener('click', () => {
          const iso2 = panel.querySelector('#mf-iso2').value.trim().toUpperCase();
          const iso3 = panel.querySelector('#mf-iso3').value.trim().toUpperCase();
          const name = panel.querySelector('#mf-name').value.trim();
          const currency = panel.querySelector('#mf-curr').value.trim().toUpperCase();
          const timezone = panel.querySelector('#mf-tz').value.trim() || 'UTC';
          const vatRate = panel.querySelector('#mf-vat').value.trim() || '—';
          let valid = true;
          const setErr = (id, msg) => {
            const el = panel.querySelector(`#err-${id}`);
            const inp = panel.querySelector(`#mf-${id}`);
            if (el) { el.textContent = msg; el.hidden = !msg; }
            if (inp) inp.classList.toggle('is-invalid', Boolean(msg));
            if (msg) valid = false;
          };
          setErr('iso2', /^[A-Z]{2}$/.test(iso2) ? '' : 'Enter exactly 2 uppercase letters.');
          setErr('iso3', /^[A-Z]{3}$/.test(iso3) ? '' : 'Enter exactly 3 uppercase letters.');
          setErr('name', name.length >= 2 ? '' : 'Country name is required.');
          setErr('curr', /^[A-Z]{3}$/.test(currency) ? '' : 'Enter a 3-letter ISO-4217 code.');
          if (!valid) return;

          store.set((s) => {
            if (isNew) {
              return { ...s, countries: [{ id: iso2, iso2, iso3, name, currency, timezone, calendar: 'Gregorian', vatRate, status: 'Active', fiscalStart: 'January' }, ...s.countries] };
            }
            return { ...s, countries: s.countries.map((c) => c.id === country.id ? { ...c, iso3, name, currency, timezone, vatRate } : c) };
          });
          close();
          showToast(isNew ? `Added ${name} (prototype memory)` : `Updated ${name} (prototype memory)`);
        });
      },
    });
  }

  function render() {
    const state = store.get();
    if (state.screen === 'login' || !state.authenticated) {
      root.innerHTML = renderLoginScreen(state, conceptId);
      bindLogin();
      return;
    }

    const facOpts = WAREHOUSES.map((w) => ({
      value: w.id,
      label: `${w.code} — ${w.name}`,
      meta: w.countryCode,
      sublabel: `${w.country} · ${w.timezone} · ${w.currency}`,
    }));

    root.innerHTML = `
      <div class="nx-app-shell ${state.sidebarCollapsed ? 'sb-is-collapsed' : ''}" data-concept="${conceptId}">
        ${renderNavHtml(state)}
        <div class="nx-main-col">
          <header class="nx-topbar">
            <div class="tb-left">
              <button type="button" class="nx-icon-btn tb-menu-btn" id="tb-menu-btn" aria-label="Open navigation menu">${icon('menu', 18)}</button>
              <div class="tb-fac-picker">
                ${renderCombobox({ id: 'hdr-facility', label: 'Active warehouse facility', value: state.facilityId, options: facOpts, iconName: 'building' })}
              </div>
              <span class="tb-concept-pill" title="Active design prototype">${esc(conceptName)}</span>
            </div>
            <div class="tb-right">
              <button type="button" class="nx-btn nx-btn-secondary nx-btn-sm tb-cmd-btn" id="tb-cmd-btn" aria-label="Open quick jump command palette">${icon('search', 14)}<span class="tb-cmd-txt">Quick jump</span><kbd class="tb-kbd">Ctrl K</kbd></button>
              <button type="button" class="nx-icon-btn" id="tb-notif-btn" aria-label="Notifications (${NOTIFICATIONS.length})">${icon('bell', 17)}</button>
              <button type="button" class="nx-btn nx-btn-ghost nx-btn-sm" id="tb-signout-btn" aria-label="Sign out">${icon('logout', 15)}<span class="tb-out-txt">Sign out</span></button>
            </div>
          </header>
          <div class="nx-subbar">
            <nav class="nx-breadcrumb" aria-label="Breadcrumb">${esc(breadcrumbFor(state.screen))}</nav>
            <div class="tb-recents">
              ${state.favorites.slice(0, 3).map((fid) => `<button type="button" class="fav-chip" data-nav="${fid}">${icon('star', 11)} ${esc(fid)}</button>`).join('')}
            </div>
          </div>
          <main class="nx-content" id="nx-main-content">${renderMain(state)}</main>
        </div>
      </div>
    `;

    bindShell(state);
    bindScreen(state);
    bindComboboxes(root, (id, val) => {
      if (id === 'hdr-facility') store.set({ facilityId: val });
      else if (id === 'dash-state') store.set({ dashboardState: val });
      else if (id === 'inv-client') store.set((s) => ({ ...s, clientId: val, invFilters: { ...s.invFilters, page: 1 } }));
      else if (id === 'inv-status') store.set((s) => ({ ...s, invFilters: { ...s.invFilters, status: val, page: 1 } }));
      else if (id === 'inv-location') store.set((s) => ({ ...s, invFilters: { ...s.invFilters, location: val, page: 1 } }));
      else if (id === 'inv-pagesize') store.set((s) => ({ ...s, invFilters: { ...s.invFilters, pageSize: Number(val), page: 1 } }));
      else if (id === 'mdm-status-filter') store.set({ masterStatus: val });
      else if (id === 'an-period') store.set({ analyticsPeriod: val });
      else if (id === 'cmp-loc') store.set({ demoLocations: [val] });
      else if (id === 'cmp-clients') store.set({ demoClients: val });
    });
    bindChartTooltips(root);
  }

  function bindLogin() {
    const form = root.querySelector('#login-form');
    const pwInp = root.querySelector('#login-password');
    const alertSlot = root.querySelector('#login-alert-slot');
    root.querySelector('#pw-toggle-btn')?.addEventListener('click', (e) => {
      const show = pwInp.type === 'password';
      pwInp.type = show ? 'text' : 'password';
      e.currentTarget.setAttribute('aria-label', show ? 'Hide password' : 'Show password');
    });
    root.querySelector('#login-sim-invalid')?.addEventListener('click', () => {
      alertSlot.innerHTML = `<div class="nx-alert nx-alert-danger" role="alert">Invalid email or password. Verify credentials and try again.</div>`;
    });
    root.querySelector('#login-sim-offline')?.addEventListener('click', () => {
      alertSlot.innerHTML = `<div class="nx-alert nx-alert-warning" role="alert">Authentication service is temporarily unreachable. Retry when connectivity returns.</div>`;
    });
    root.querySelector('#login-demo-enter')?.addEventListener('click', () => navigate('dashboard'));
    form?.addEventListener('submit', (e) => {
      e.preventDefault();
      const email = root.querySelector('#login-email').value.trim();
      const pw = pwInp.value.trim();
      if (!email || !email.includes('@')) {
        alertSlot.innerHTML = `<div class="nx-alert nx-alert-danger" role="alert">Please enter a valid work email address.</div>`;
        return;
      }
      if (!pw) {
        alertSlot.innerHTML = `<div class="nx-alert nx-alert-danger" role="alert">Password is required.</div>`;
        return;
      }
      const btn = root.querySelector('#login-submit-btn');
      btn.disabled = true;
      btn.textContent = 'Signing in…';
      setTimeout(() => {
        showToast('Signed into synthetic prototype workspace');
        navigate('dashboard');
      }, 450);
    });
  }

  function bindShell(state) {
    root.querySelectorAll('[data-nav]').forEach((el) => {
      el.addEventListener('click', (e) => {
        e.preventDefault();
        navigate(el.getAttribute('data-nav'));
      });
    });
    root.querySelectorAll('[data-group-toggle]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const gid = btn.getAttribute('data-group-toggle');
        store.set((s) => ({ ...s, openGroups: { ...s.openGroups, [gid]: !(s.openGroups[gid] ?? true) } }));
      });
    });
    root.querySelector('#sb-collapse-btn')?.addEventListener('click', () => {
      store.set((s) => ({ ...s, sidebarCollapsed: !s.sidebarCollapsed }));
    });
    root.querySelector('#tb-menu-btn')?.addEventListener('click', () => { mobileNavOpen = true; render(); });
    root.querySelector('#sb-mobile-close')?.addEventListener('click', () => { mobileNavOpen = false; render(); });
    root.querySelector('#mobile-nav-backdrop')?.addEventListener('click', () => { mobileNavOpen = false; render(); });
    root.querySelector('#sb-search-input')?.addEventListener('input', (e) => {
      navFilter = e.target.value;
      const pos = e.target.selectionStart;
      render();
      const ni = root.querySelector('#sb-search-input');
      if (ni) { ni.focus(); ni.setSelectionRange(pos, pos); }
    });
    root.querySelector('#sb-reset-btn')?.addEventListener('click', () => {
      store.reset();
      showToast('Demo data reset to deterministic baseline');
    });
    root.querySelector('#tb-cmd-btn')?.addEventListener('click', openCommandPalette);
    root.querySelector('#tb-notif-btn')?.addEventListener('click', () => {
      openOverlay({
        title: 'Operational notifications',
        subtitle: 'Synthetic alert feed',
        variant: 'drawer',
        bodyHtml: NOTIFICATIONS.map((n) => `
          <div class="exc-row">${renderBadge(n.level, n.level === 'danger' ? 'badge-danger' : n.level === 'warning' ? 'badge-warning' : 'badge-info')}<div class="exc-body"><strong>${esc(n.title)}</strong><div class="muted">${esc(n.meta)}</div></div></div>
        `).join(''),
        footerHtml: `<button type="button" class="nx-btn nx-btn-secondary" data-close-overlay>Close</button>`,
      });
    });
    root.querySelector('#tb-signout-btn')?.addEventListener('click', () => navigate('login'));
  }

  function bindScreen(state) {
    // Dashboard actions
    root.querySelectorAll('[data-dash-action]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const act = btn.getAttribute('data-dash-action');
        if (act === 'retry') store.set({ dashboardState: 'live' });
        else showToast('Operational snapshot refreshed (synthetic)');
      });
    });

    // Inventory interactions
    const invSearch = root.querySelector('#inv-search-input');
    if (invSearch) {
      invSearch.addEventListener('input', (e) => {
        const v = e.target.value;
        const pos = e.target.selectionStart;
        store.set((s) => ({ ...s, invFilters: { ...s.invFilters, q: v, page: 1 } }));
        const ni = root.querySelector('#inv-search-input');
        if (ni) { ni.focus(); ni.setSelectionRange(pos, pos); }
      });
    }
    root.querySelector('#inv-density-toggle')?.addEventListener('click', () => {
      store.set((s) => ({ ...s, density: s.density === 'compact' ? 'comfortable' : 'compact' }));
    });
    root.querySelector('#inv-cols-btn')?.addEventListener('click', () => {
      const colLabels = { sku: 'SKU / Barcode', name: 'Product', loc: 'Location', lot: 'Lot / Expiry', avail: 'Available', alloc: 'Allocated', quar: 'Quarantine', dmg: 'Damaged', total: 'Total', status: 'Status' };
      openOverlay({
        title: 'Visible columns',
        bodyHtml: Object.entries(colLabels).map(([k, lbl]) => `
          <label class="col-chk-row"><input type="checkbox" data-col-key="${k}" ${state.invCols[k] ? 'checked' : ''} /><span>${esc(lbl)}</span></label>
        `).join(''),
        footerHtml: `<button type="button" class="nx-btn nx-btn-primary" data-close-overlay>Done</button>`,
        onBind(panel) {
          panel.querySelectorAll('[data-col-key]').forEach((chk) => {
            chk.addEventListener('change', () => {
              const k = chk.getAttribute('data-col-key');
              store.set((s) => ({ ...s, invCols: { ...s.invCols, [k]: chk.checked } }));
            });
          });
        },
      });
    });
    root.querySelectorAll('[data-sort]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const col = btn.getAttribute('data-sort');
        store.set((s) => ({
          ...s,
          invFilters: {
            ...s.invFilters,
            sortBy: col,
            sortDir: s.invFilters.sortBy === col && s.invFilters.sortDir === 'asc' ? 'desc' : 'asc',
          },
        }));
      });
    });
    root.querySelectorAll('[data-clear-chip]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const k = btn.getAttribute('data-clear-chip');
        if (k === 'client') store.set((s) => ({ ...s, clientId: 'ALL', invFilters: { ...s.invFilters, page: 1 } }));
        else store.set((s) => ({ ...s, invFilters: { ...s.invFilters, [k]: k === 'q' ? '' : 'ALL', page: 1 } }));
      });
    });
    root.querySelector('#inv-clear-all')?.addEventListener('click', () => {
      store.set((s) => ({ ...s, clientId: 'ALL', invFilters: { ...s.invFilters, q: '', status: 'ALL', location: 'ALL', page: 1 } }));
    });
    root.querySelector('#inv-prev')?.addEventListener('click', () => store.set((s) => ({ ...s, invFilters: { ...s.invFilters, page: Math.max(1, s.invFilters.page - 1) } })));
    root.querySelector('#inv-next')?.addEventListener('click', () => store.set((s) => ({ ...s, invFilters: { ...s.invFilters, page: s.invFilters.page + 1 } })));
    root.querySelector('#inv-select-all')?.addEventListener('change', (e) => {
      const rows = getFilteredInventory(state);
      const start = (state.invFilters.page - 1) * state.invFilters.pageSize;
      const ids = rows.slice(start, start + state.invFilters.pageSize).map((r) => r.id);
      store.set({ invSelected: e.target.checked ? ids : [] });
    });
    root.querySelectorAll('.inv-row-chk').forEach((chk) => {
      chk.addEventListener('change', () => {
        const id = chk.getAttribute('data-id');
        store.set((s) => ({
          ...s,
          invSelected: chk.checked ? Array.from(new Set([...s.invSelected, id])) : s.invSelected.filter((x) => x !== id),
        }));
      });
    });
    root.querySelector('#inv-bulk-clear')?.addEventListener('click', () => store.set({ invSelected: [] }));
    root.querySelector('#inv-bulk-hold')?.addEventListener('click', () => {
      showToast(`Flagged ${state.invSelected.length} SKU-lot lines for cycle count (prototype)`);
      store.set({ invSelected: [] });
    });
    root.querySelectorAll('[data-inv-inspect]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const r = state.inventory.find((x) => x.id === btn.getAttribute('data-inv-inspect'));
        if (!r) return;
        const total = r.avail + r.alloc + r.quar + r.dmg;
        openOverlay({
          title: r.sku,
          subtitle: r.name,
          variant: 'drawer',
          bodyHtml: `
            <div class="detail-kv">
              <div><span class="muted">Status</span>${renderBadge(r.status)}</div>
              <div><span class="muted">Barcode</span><span class="mono">${esc(r.barcode)}</span></div>
              <div><span class="muted">Location</span><span class="mono">${esc(r.loc)}</span></div>
              <div><span class="muted">Lot / Expiry</span><span class="mono">${esc(r.lot)} · ${esc(r.expiry)}</span></div>
              <div><span class="muted">Available</span><strong class="tabular-nums">${r.avail} ${esc(r.uom)}</strong></div>
              <div><span class="muted">Allocated</span><strong class="tabular-nums">${r.alloc} ${esc(r.uom)}</strong></div>
              <div><span class="muted">Quarantine</span><strong class="tabular-nums">${r.quar} ${esc(r.uom)}</strong></div>
              <div><span class="muted">Damaged</span><strong class="tabular-nums">${r.dmg} ${esc(r.uom)}</strong></div>
              <div><span class="muted">Total On Hand</span><strong class="tabular-nums">${total} ${esc(r.uom)}</strong></div>
              <div><span class="muted">Unit Cost (Partition)</span><strong class="tabular-nums">${esc(r.currency)} ${r.unitCost.toLocaleString()}</strong></div>
              <div><span class="muted">Last Movement</span><span>${esc(r.lastMove)}</span></div>
            </div>
          `,
          footerHtml: `<button type="button" class="nx-btn nx-btn-secondary" data-close-overlay>Close</button>`,
        });
      });
    });

    // Master Data
    const mdmSearch = root.querySelector('#mdm-search-input');
    if (mdmSearch) {
      mdmSearch.addEventListener('input', (e) => {
        const v = e.target.value;
        const pos = e.target.selectionStart;
        store.set({ masterSearch: v });
        const ni = root.querySelector('#mdm-search-input');
        if (ni) { ni.focus(); ni.setSelectionRange(pos, pos); }
      });
    }
    root.querySelector('#mdm-new-btn')?.addEventListener('click', () => openCountryFormModal('new'));
    root.querySelectorAll('[data-mdm-view]').forEach((b) => b.addEventListener('click', () => {
      const c = state.countries.find((x) => x.id === b.getAttribute('data-mdm-view'));
      if (c) openCountryFormModal('view', c);
    }));
    root.querySelectorAll('[data-mdm-edit]').forEach((b) => b.addEventListener('click', () => {
      const c = state.countries.find((x) => x.id === b.getAttribute('data-mdm-edit'));
      if (c) openCountryFormModal('edit', c);
    }));
    root.querySelectorAll('[data-mdm-deact]').forEach((b) => b.addEventListener('click', () => {
      const c = state.countries.find((x) => x.id === b.getAttribute('data-mdm-deact'));
      if (!c) return;
      openOverlay({
        title: `Deactivate ${c.name}?`,
        bodyHtml: `<p>This marks <strong>${esc(c.name)} (${esc(c.iso2)})</strong> inactive in prototype memory only.</p>`,
        footerHtml: `<button type="button" class="nx-btn nx-btn-secondary" data-close-overlay>Cancel</button><button type="button" class="nx-btn nx-btn-danger" id="confirm-deact-btn">Deactivate</button>`,
        onBind(panel, close) {
          panel.querySelector('#confirm-deact-btn').addEventListener('click', () => {
            store.set((s) => ({ ...s, countries: s.countries.map((x) => x.id === c.id ? { ...x, status: 'Inactive' } : x) }));
            close();
            showToast(`Deactivated ${c.name} (prototype)`);
          });
        },
      });
    }));

    // Receiving
    root.querySelector('#rcv-scan-form')?.addEventListener('submit', (e) => {
      e.preventDefault();
      const inp = root.querySelector('#rcv-barcode-input');
      const code = inp.value.trim();
      const match = state.receiving.lines.find((l) => l.barcode === code || l.sku.toLowerCase() === code.toLowerCase());
      if (!match) {
        showToast(`Barcode "${code || '(empty)'}" not on this ASN`, 'error');
        inp.focus();
        return;
      }
      store.set((s) => ({
        ...s,
        receiving: {
          ...s.receiving,
          lines: s.receiving.lines.map((l) => l.id === match.id ? { ...l, received: l.received + 1 } : l),
        },
      }));
      showToast(`+1 scanned for ${match.sku}`);
      const ni = root.querySelector('#rcv-barcode-input');
      if (ni) { ni.value = ''; ni.focus(); }
    });
    root.querySelectorAll('.rcv-qty-inp').forEach((inp) => {
      inp.addEventListener('change', () => {
        const id = inp.getAttribute('data-rcv-id');
        const field = inp.getAttribute('data-field');
        const v = Math.max(0, Number(inp.value) || 0);
        store.set((s) => ({
          ...s,
          receiving: {
            ...s.receiving,
            lines: s.receiving.lines.map((l) => l.id === id ? { ...l, [field]: v } : l),
          },
        }));
      });
    });
    root.querySelector('#rcv-confirm-btn')?.addEventListener('click', () => {
      const over = state.receiving.lines.some((l) => l.received + l.damaged > l.expected);
      if (over) {
        showToast('Resolve over-received quantities before confirming', 'error');
        return;
      }
      store.set((s) => ({ ...s, receiving: { ...s.receiving, status: 'Completed' } }));
      showToast('Receipt confirmed in prototype memory (not persisted to backend)');
    });

    // Analytics
    root.querySelectorAll('[data-an-tab]').forEach((b) => b.addEventListener('click', () => store.set({ analyticsTab: b.getAttribute('data-an-tab') })));
    root.querySelector('#an-refresh-btn')?.addEventListener('click', () => showToast('Analytics refreshed (synthetic)'));

    // Public tracking
    root.querySelectorAll('[data-trk-mode]').forEach((b) => b.addEventListener('click', () => store.set({ trackingMode: b.getAttribute('data-trk-mode') })));
    root.querySelector('#trk-form')?.addEventListener('submit', (e) => {
      e.preventDefault();
      const q = root.querySelector('#trk-input').value.trim();
      store.set({ trackingQuery: q, trackingMode: q.toUpperCase() === 'NX-2026-KTM-8841' ? 'valid' : 'missing' });
    });

    // Component showcase overlays
    root.querySelector('#cmp-open-modal')?.addEventListener('click', () => openCountryFormModal('new'));
    root.querySelector('#cmp-open-drawer')?.addEventListener('click', () => openOverlay({
      title: 'Location detail drawer',
      subtitle: LOCATION_HIERARCHY[0].path,
      variant: 'drawer',
      bodyHtml: `<p>Hierarchical cold-chain bin supporting lot expiry and FEFO allocation.</p>`,
      footerHtml: `<button type="button" class="nx-btn nx-btn-secondary" data-close-overlay>Close</button>`,
    }));
    root.querySelector('#cmp-open-confirm')?.addEventListener('click', () => openOverlay({
      title: 'Confirm quarantine hold',
      bodyHtml: `<p>Place <strong>LOT-PHR-9942</strong> on quality hold? Pick waves will stop allocating this lot.</p>`,
      footerHtml: `<button type="button" class="nx-btn nx-btn-secondary" data-close-overlay>Cancel</button><button type="button" class="nx-btn nx-btn-danger" data-close-overlay>Place hold</button>`,
    }));
    root.querySelector('#cmp-toast-btn')?.addEventListener('click', () => showToast('Action completed successfully'));
  }

  // Global Ctrl+K shortcut
  window.addEventListener('keydown', (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
      e.preventDefault();
      if (store.get().authenticated) openCommandPalette();
    }
  });

  store.subscribe(render);
  render();
}
