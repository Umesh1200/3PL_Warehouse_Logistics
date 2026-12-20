/**
 * Independent per-concept state store backed by localStorage.
 * Experimenting in Concept A never mutates Concept B or Concept C.
 */
import { INITIAL_INVENTORY, INITIAL_COUNTRIES, INITIAL_RECEIVING } from './data.js';

function clone(v) {
  return JSON.parse(JSON.stringify(v));
}

export function defaultState(conceptId) {
  return {
    conceptId,
    authenticated: true,
    screen: 'dashboard',
    facilityId: 'FAC-KTM1',
    clientId: 'ALL',
    dashboardState: 'live',
    density: conceptId === 'concept-c' ? 'compact' : 'comfortable',
    sidebarCollapsed: false,
    openGroups: { overview: true, operations: true, outbound: conceptId !== 'concept-b', analytics: true, master: false, system: false },
    favorites: ['dashboard', 'inventory', 'receiving'],
    recents: ['dashboard', 'inventory', 'master'],
    inventory: clone(INITIAL_INVENTORY),
    invFilters: { q: '', status: 'ALL', location: 'ALL', sortBy: 'sku', sortDir: 'asc', page: 1, pageSize: 10 },
    invCols: { sku: true, name: true, client: true, loc: true, lot: true, avail: true, alloc: true, quar: true, dmg: true, total: true, status: true },
    invSelected: [],
    countries: clone(INITIAL_COUNTRIES),
    masterSearch: '',
    masterStatus: 'ALL',
    masterSort: { col: 'name', dir: 'asc' },
    receiving: clone(INITIAL_RECEIVING),
    analyticsTab: 'overview',
    analyticsPeriod: '30d',
    trackingQuery: 'NX-2026-KTM-8841',
    trackingMode: 'valid',
    demoLocations: ['LOC-KTM-C1'],
    demoClients: ['CLI-HSE'],
    demoRange: { from: '2026-12-01', to: '2026-12-20' },
  };
}

export function createStore(conceptId) {
  const key = `nexus3pl_p774_${conceptId}_v1`;
  let state;
  try {
    const saved = localStorage.getItem(key);
    state = saved ? { ...defaultState(conceptId), ...JSON.parse(saved) } : defaultState(conceptId);
  } catch {
    state = defaultState(conceptId);
  }

  const listeners = new Set();

  function persist() {
    try {
      localStorage.setItem(key, JSON.stringify(state));
    } catch {
      // Ignore quota errors in private browsing
    }
  }

  return {
    get() { return state; },
    set(patch) {
      state = typeof patch === 'function' ? patch(state) : { ...state, ...patch };
      persist();
      listeners.forEach((fn) => fn(state));
    },
    reset() {
      state = defaultState(conceptId);
      persist();
      listeners.forEach((fn) => fn(state));
    },
    subscribe(fn) {
      listeners.add(fn);
      return () => listeners.delete(fn);
    },
  };
}
