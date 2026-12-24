import type { FacilityDto } from '../../types/auth';

const COORD_SCALE = 1e5;
const EDGE_GRID_DEG = 0.02;
const PLACE_GRID_DEG = 0.05;
const CACHE_NAME = 'nexus3pl-mapnav-v1';

export interface LatLngPoint {
  lat: number;
  lng: number;
}

export interface RoadGraphData {
  nodeCount: number;
  edgeCount: number;
  nodeLat: Int32Array;
  nodeLon: Int32Array;
  edgeFrom: Uint32Array;
  edgeTo: Uint32Array;
  edgeDist: Uint32Array;
  edgeNameId: Uint16Array;
  edgeClass: Uint8Array;
  edgeGeomOffset: Uint32Array;
  geomLat: Int32Array;
  geomLon: Int32Array;
  names: string[];
  adjHead: Int32Array;
  adjEdge: Int32Array;
  adjTo: Int32Array;
  edgeGrid: Map<number, number[]>;
}

export interface PlaceRecord {
  name: string;
  lat: number;
  lng: number;
  rank: number;
  alias: string;
  searchName: string;
  searchAlias: string;
}

export interface PlaceIndexData {
  places: PlaceRecord[];
  grid: Map<string, number[]>;
}

export type RouteStepType = 'continue' | 'turn-left' | 'turn-right' | 'arrive';

export interface RouteStep {
  label: string;
  distance: number;
  startIndex: number;
  endIndex: number;
  type: RouteStepType;
}

export interface ComputedRoute {
  coords: [number, number][];
  segNames: string[];
  distance: number;
  expanded: number;
  ms: number;
  steps: RouteStep[];
}

export interface NavEngineStats {
  loadMs: number;
  nodes: number;
  edges: number;
  places: number;
}

export interface NavEngineBundle {
  roads: RoadGraphData;
  placeIndex: PlaceIndexData;
  stats: NavEngineStats;
}

export interface FacilityHub {
  lat: number;
  lng: number;
  label: string;
}

const NEPAL_FACILITY_HUBS: Array<{ keywords: string[]; hub: FacilityHub }> = [
  { keywords: ['kathmandu', 'ktm', 'baneshwor', 'balaju', 'kalanki'], hub: { lat: 27.707, lng: 85.33, label: 'Kathmandu Hub' } },
  { keywords: ['lalitpur', 'patan'], hub: { lat: 27.6644, lng: 85.3188, label: 'Lalitpur Hub' } },
  { keywords: ['bhaktapur'], hub: { lat: 27.671, lng: 85.4298, label: 'Bhaktapur Hub' } },
  { keywords: ['pokhara', 'pkr'], hub: { lat: 28.2096, lng: 83.9856, label: 'Pokhara Hub' } },
  { keywords: ['birgunj', 'birganj', 'parsa'], hub: { lat: 27.0104, lng: 84.877, label: 'Birgunj Dry Port Hub' } },
  { keywords: ['biratnagar', 'morang'], hub: { lat: 26.4525, lng: 87.2718, label: 'Biratnagar Hub' } },
  { keywords: ['bhairahawa', 'siddharthanagar'], hub: { lat: 27.5057, lng: 83.45, label: 'Bhairahawa Hub' } },
  { keywords: ['butwal', 'rupan'], hub: { lat: 27.7006, lng: 83.4484, label: 'Butwal Hub' } },
  { keywords: ['hetauda'], hub: { lat: 27.4287, lng: 85.0322, label: 'Hetauda Hub' } },
  { keywords: ['bharatpur', 'chitwan', 'narayangadh'], hub: { lat: 27.6833, lng: 84.4333, label: 'Bharatpur Hub' } },
  { keywords: ['nepalgunj', 'nepalganj'], hub: { lat: 28.05, lng: 81.6167, label: 'Nepalgunj Hub' } },
  { keywords: ['dhangadhi'], hub: { lat: 28.6852, lng: 80.6216, label: 'Dhangadhi Hub' } },
  { keywords: ['itahari'], hub: { lat: 26.6646, lng: 87.2718, label: 'Itahari Hub' } },
  { keywords: ['dharan'], hub: { lat: 26.8065, lng: 87.2846, label: 'Dharan Hub' } },
  { keywords: ['janakpur'], hub: { lat: 26.7288, lng: 85.925, label: 'Janakpur Hub' } },
  { keywords: ['simara'], hub: { lat: 27.1636, lng: 84.9794, label: 'Simara Hub' } },
];

export const DEFAULT_NEPAL_HUB: FacilityHub = {
  lat: 27.707,
  lng: 85.33,
  label: 'Kathmandu Valley Hub',
};

export function resolveFacilityHub(facility: FacilityDto | null): { hub: FacilityHub; isNepal: boolean } {
  if (!facility) return { hub: DEFAULT_NEPAL_HUB, isNepal: true };
  const hay = `${facility.name || ''} ${facility.city || ''} ${facility.facilityCode || ''} ${facility.timezone || ''}`.toLowerCase();

  for (const entry of NEPAL_FACILITY_HUBS) {
    if (entry.keywords.some((kw) => hay.includes(kw))) {
      return { hub: entry.hub, isNepal: true };
    }
  }
  if (hay.includes('nepal') || hay.includes('asia/kathmandu') || hay.includes('asia/katmandu')) {
    return {
      hub: { ...DEFAULT_NEPAL_HUB, label: facility.name || DEFAULT_NEPAL_HUB.label },
      isNepal: true,
    };
  }
  return { hub: DEFAULT_NEPAL_HUB, isNepal: false };
}

const toRad = (deg: number): number => (deg * Math.PI) / 180;

export function haversineMeters(lat1: number, lon1: number, lat2: number, lon2: number): number {
  const R = 6371000;
  const dLat = toRad(lat2 - lat1);
  const dLon = toRad(lon2 - lon1);
  const r1 = toRad(lat1);
  const r2 = toRad(lat2);
  const h =
    Math.sin(dLat / 2) * Math.sin(dLat / 2) +
    Math.sin(dLon / 2) * Math.sin(dLon / 2) * Math.cos(r1) * Math.cos(r2);
  return 2 * R * Math.asin(Math.min(1, Math.sqrt(h)));
}

function bearingDeg(lat1: number, lon1: number, lat2: number, lon2: number): number {
  const r1 = toRad(lat1);
  const r2 = toRad(lat2);
  const dLon = toRad(lon2 - lon1);
  const y = Math.sin(dLon) * Math.cos(r2);
  const x = Math.cos(r1) * Math.sin(r2) - Math.sin(r1) * Math.cos(r2) * Math.cos(dLon);
  return ((Math.atan2(y, x) * 180) / Math.PI + 360) % 360;
}

export function formatDistanceKm(meters: number): string {
  return `${(meters / 1000).toFixed(meters >= 10000 ? 1 : 2)} km`;
}

export function formatEtaMinutes(meters: number, speedKmh: number): string {
  if (!Number.isFinite(meters) || meters <= 0 || !Number.isFinite(speedKmh) || speedKmh <= 0) {
    return '—';
  }
  const mins = Math.max(1, Math.round((meters / 1000 / speedKmh) * 60));
  if (mins < 60) return `${mins} min`;
  const h = Math.floor(mins / 60);
  const rem = mins % 60;
  return rem ? `${h}h ${rem}m` : `${h}h`;
}

export function formatTurnDistance(meters: number): string {
  if (!Number.isFinite(meters) || meters <= 0) return 'Now';
  if (meters < 1000) return `${Math.round(meters / 10) * 10} m`;
  return `${(meters / 1000).toFixed(1)} km`;
}

function normalizeSearchText(value: string): string {
  return String(value || '')
    .toLocaleLowerCase()
    .replace(/[_,-]+/g, ' ')
    .replace(/\s+/g, ' ')
    .trim();
}

export async function fetchMaybeGzipArrayBuffer(url: string): Promise<ArrayBuffer> {
  let response: Response | null = null;
  try {
    if (typeof window !== 'undefined' && 'caches' in window) {
      const cache = await caches.open(CACHE_NAME);
      const cached = await cache.match(url);
      if (cached) {
        response = cached;
      } else {
        const fresh = await fetch(url);
        if (!fresh.ok) throw new Error(`HTTP ${fresh.status} for ${url}`);
        await cache.put(url, fresh.clone());
        response = fresh;
      }
    }
  } catch {
    // Cache API unavailable or blocked — fall back to direct fetch.
  }

  if (!response) {
    response = await fetch(url);
    if (!response.ok) throw new Error(`HTTP ${response.status} for ${url}`);
  }

  const rawBuf = await response.arrayBuffer();
  const bytes = new Uint8Array(rawBuf);

  // Only decompress when bytes start with the gzip magic header (0x1f 0x8b).
  // Servers sending Content-Encoding: gzip auto-decompress before JS sees the buffer.
  if (bytes.length >= 2 && bytes[0] === 0x1f && bytes[1] === 0x8b) {
    if (typeof DecompressionStream !== 'undefined') {
      const ds = new DecompressionStream('gzip');
      const stream = new Blob([bytes]).stream().pipeThrough(ds);
      return new Response(stream).arrayBuffer();
    }
    throw new Error('Browser does not support DecompressionStream for gzip map assets.');
  }
  return rawBuf;
}

export function parseRoadGraphBinary(arrayBuffer: ArrayBuffer): RoadGraphData {
  const view = new DataView(arrayBuffer);
  const magic = String.fromCharCode(
    view.getUint8(0),
    view.getUint8(1),
    view.getUint8(2),
    view.getUint8(3)
  );
  if (magic !== 'N3RG') {
    throw new Error(`Invalid road graph magic: ${magic}`);
  }
  const version = view.getUint32(4, true);
  if (version !== 1) {
    throw new Error(`Unsupported road graph version: ${version}`);
  }

  const nodeCount = view.getUint32(8, true);
  const edgeCount = view.getUint32(12, true);
  const geomCount = view.getUint32(16, true);
  const nameTableBytes = view.getUint32(20, true);

  const align4 = (n: number) => (n + 3) & ~3;
  let offset = 24;
  const nodeLat = new Int32Array(arrayBuffer, offset, nodeCount); offset += nodeCount * 4;
  const nodeLon = new Int32Array(arrayBuffer, offset, nodeCount); offset += nodeCount * 4;
  const edgeFrom = new Uint32Array(arrayBuffer, offset, edgeCount); offset += edgeCount * 4;
  const edgeTo = new Uint32Array(arrayBuffer, offset, edgeCount); offset += edgeCount * 4;
  const edgeDist = new Uint32Array(arrayBuffer, offset, edgeCount); offset += edgeCount * 4;
  const edgeNameId = new Uint16Array(arrayBuffer, offset, edgeCount); offset += align4(edgeCount * 2);
  const edgeClass = new Uint8Array(arrayBuffer, offset, edgeCount); offset += align4(edgeCount);
  const edgeGeomOffset = new Uint32Array(arrayBuffer, offset, edgeCount + 1); offset += (edgeCount + 1) * 4;
  const geomLat = new Int32Array(arrayBuffer, offset, geomCount); offset += geomCount * 4;
  const geomLon = new Int32Array(arrayBuffer, offset, geomCount); offset += geomCount * 4;
  const nameBytes = new Uint8Array(arrayBuffer, offset, nameTableBytes);
  const names = new TextDecoder('utf-8').decode(nameBytes).split('\0');

  const deg = new Int32Array(nodeCount);
  for (let e = 0; e < edgeCount; e++) {
    deg[edgeFrom[e]]++;
    deg[edgeTo[e]]++;
  }
  const adjHead = new Int32Array(nodeCount + 1);
  for (let n = 0; n < nodeCount; n++) {
    adjHead[n + 1] = adjHead[n] + deg[n];
  }
  const adjEdge = new Int32Array(edgeCount * 2);
  const adjTo = new Int32Array(edgeCount * 2);
  const cursor = new Int32Array(nodeCount);
  cursor.set(adjHead.subarray(0, nodeCount));
  for (let e = 0; e < edgeCount; e++) {
    const a = edgeFrom[e];
    const b = edgeTo[e];
    const pa = cursor[a]++;
    adjEdge[pa] = e;
    adjTo[pa] = b;
    const pb = cursor[b]++;
    adjEdge[pb] = e;
    adjTo[pb] = a;
  }

  const edgeGrid = new Map<number, number[]>();
  const registerCell = (cellLat: number, cellLon: number, edgeIdx: number) => {
    const key = (cellLat + 2000) * 10000 + (cellLon + 20000);
    let list = edgeGrid.get(key);
    if (!list) {
      list = [];
      edgeGrid.set(key, list);
    }
    if (list[list.length - 1] !== edgeIdx) {
      list.push(edgeIdx);
    }
  };
  const scaleCell = 1 / EDGE_GRID_DEG;
  for (let e = 0; e < edgeCount; e++) {
    const a = edgeFrom[e];
    const b = edgeTo[e];
    registerCell(
      Math.floor((nodeLat[a] / COORD_SCALE) * scaleCell),
      Math.floor((nodeLon[a] / COORD_SCALE) * scaleCell),
      e
    );
    registerCell(
      Math.floor((nodeLat[b] / COORD_SCALE) * scaleCell),
      Math.floor((nodeLon[b] / COORD_SCALE) * scaleCell),
      e
    );
    const gs = edgeGeomOffset[e];
    const ge = edgeGeomOffset[e + 1];
    const step = Math.max(1, Math.floor((ge - gs) / 16));
    for (let g = gs; g < ge; g += step) {
      registerCell(
        Math.floor((geomLat[g] / COORD_SCALE) * scaleCell),
        Math.floor((geomLon[g] / COORD_SCALE) * scaleCell),
        e
      );
    }
  }

  return {
    nodeCount,
    edgeCount,
    nodeLat,
    nodeLon,
    edgeFrom,
    edgeTo,
    edgeDist,
    edgeNameId,
    edgeClass,
    edgeGeomOffset,
    geomLat,
    geomLon,
    names,
    adjHead,
    adjEdge,
    adjTo,
    edgeGrid,
  };
}

function getEdgeCoords(rd: RoadGraphData, edgeIndex: number) {
  const a = rd.edgeFrom[edgeIndex];
  const b = rd.edgeTo[edgeIndex];
  const gs = rd.edgeGeomOffset[edgeIndex];
  const ge = rd.edgeGeomOffset[edgeIndex + 1];
  const len = 2 + (ge - gs);
  const lats = new Float64Array(len);
  const lons = new Float64Array(len);
  lats[0] = rd.nodeLat[a] / COORD_SCALE;
  lons[0] = rd.nodeLon[a] / COORD_SCALE;
  for (let i = 0; i < ge - gs; i++) {
    lats[i + 1] = rd.geomLat[gs + i] / COORD_SCALE;
    lons[i + 1] = rd.geomLon[gs + i] / COORD_SCALE;
  }
  lats[len - 1] = rd.nodeLat[b] / COORD_SCALE;
  lons[len - 1] = rd.nodeLon[b] / COORD_SCALE;
  return { lats, lons, len };
}

export interface RoadSnap {
  edge: number;
  vIdx: number;
  lat: number;
  lng: number;
  fromNode: number;
  toNode: number;
  distFrom: number;
  distTo: number;
}

export function findNearestRoadSnap(rd: RoadGraphData, lat: number, lng: number): RoadSnap | null {
  const scaleCell = 1 / EDGE_GRID_DEG;
  const baseLat = Math.floor(lat * scaleCell);
  const baseLon = Math.floor(lng * scaleCell);
  const tested = new Set<number>();

  let bestEdge = -1;
  let bestVIdx = 0;
  let bestDist = Infinity;

  for (let radius = 0; radius <= 5; radius++) {
    for (let dLat = -radius; dLat <= radius; dLat++) {
      for (let dLon = -radius; dLon <= radius; dLon++) {
        if (radius > 0 && Math.abs(dLat) < radius && Math.abs(dLon) < radius) continue;
        const key = (baseLat + dLat + 2000) * 10000 + (baseLon + dLon + 20000);
        const list = rd.edgeGrid.get(key);
        if (!list) continue;
        for (let i = 0; i < list.length; i++) {
          const e = list[i];
          if (tested.has(e)) continue;
          tested.add(e);
          const a = rd.edgeFrom[e];
          const b = rd.edgeTo[e];
          const dA = haversineMeters(lat, lng, rd.nodeLat[a] / COORD_SCALE, rd.nodeLon[a] / COORD_SCALE);
          if (dA < bestDist) {
            bestDist = dA;
            bestEdge = e;
            bestVIdx = 0;
          }
          const gs = rd.edgeGeomOffset[e];
          const ge = rd.edgeGeomOffset[e + 1];
          for (let g = gs; g < ge; g++) {
            const dG = haversineMeters(lat, lng, rd.geomLat[g] / COORD_SCALE, rd.geomLon[g] / COORD_SCALE);
            if (dG < bestDist) {
              bestDist = dG;
              bestEdge = e;
              bestVIdx = 1 + (g - gs);
            }
          }
          const dB = haversineMeters(lat, lng, rd.nodeLat[b] / COORD_SCALE, rd.nodeLon[b] / COORD_SCALE);
          if (dB < bestDist) {
            bestDist = dB;
            bestEdge = e;
            bestVIdx = 1 + (ge - gs);
          }
        }
      }
    }
    if (bestEdge !== -1 && (bestDist < 1200 || radius >= 2)) break;
  }

  if (bestEdge === -1) return null;
  const { lats, lons, len } = getEdgeCoords(rd, bestEdge);
  let distFrom = 0;
  for (let i = 1; i <= bestVIdx; i++) {
    distFrom += haversineMeters(lats[i - 1], lons[i - 1], lats[i], lons[i]);
  }
  let distTo = 0;
  for (let i = bestVIdx + 1; i < len; i++) {
    distTo += haversineMeters(lats[i - 1], lons[i - 1], lats[i], lons[i]);
  }
  return {
    edge: bestEdge,
    vIdx: bestVIdx,
    lat: lats[bestVIdx],
    lng: lons[bestVIdx],
    fromNode: rd.edgeFrom[bestEdge],
    toNode: rd.edgeTo[bestEdge],
    distFrom,
    distTo,
  };
}

class FastMinHeap {
  private nodes: Int32Array;
  private priorities: Float64Array;
  public length = 0;

  constructor(capacity = 1024) {
    this.nodes = new Int32Array(capacity);
    this.priorities = new Float64Array(capacity);
  }

  private grow() {
    const cap = this.nodes.length * 2;
    const nextNodes = new Int32Array(cap);
    const nextPrio = new Float64Array(cap);
    nextNodes.set(this.nodes);
    nextPrio.set(this.priorities);
    this.nodes = nextNodes;
    this.priorities = nextPrio;
  }

  push(node: number, priority: number) {
    if (this.length >= this.nodes.length) this.grow();
    let i = this.length++;
    while (i > 0) {
      const p = (i - 1) >> 1;
      if (this.priorities[p] <= priority) break;
      this.nodes[i] = this.nodes[p];
      this.priorities[i] = this.priorities[p];
      i = p;
    }
    this.nodes[i] = node;
    this.priorities[i] = priority;
  }

  pop(): number {
    if (this.length === 0) return -1;
    const top = this.nodes[0];
    const last = --this.length;
    if (last > 0) {
      const node = this.nodes[last];
      const prio = this.priorities[last];
      let i = 0;
      while (true) {
        const left = (i << 1) + 1;
        const right = left + 1;
        if (left >= last) break;
        let smallest = left;
        if (right < last && this.priorities[right] < this.priorities[left]) {
          smallest = right;
        }
        if (prio <= this.priorities[smallest]) break;
        this.nodes[i] = this.nodes[smallest];
        this.priorities[i] = this.priorities[smallest];
        i = smallest;
      }
      this.nodes[i] = node;
      this.priorities[i] = prio;
    }
    return top;
  }
}

export function buildDirections(coords: [number, number][], segNames: string[] = []): RouteStep[] {
  if (coords.length < 2) return [];
  const steps: RouteStep[] = [];
  let segDist = 0;
  let prevBearing: number | null = null;
  let segStart = 0;
  let currentRoad = segNames[0] || '';

  const pushContinue = (startIdx: number, endIdx: number, roadName: string) => {
    if (segDist <= 15) {
      segDist = 0;
      return;
    }
    steps.push({
      label: roadName ? `Continue on ${roadName}` : 'Continue',
      distance: segDist,
      startIndex: startIdx,
      endIndex: endIdx,
      type: 'continue',
    });
    segDist = 0;
  };

  for (let i = 1; i < coords.length; i++) {
    const a = coords[i - 1];
    const b = coords[i];
    const curBearing = bearingDeg(a[0], a[1], b[0], b[1]);
    const d = haversineMeters(a[0], a[1], b[0], b[1]);
    const nextRoad = segNames[i - 1] || currentRoad;

    if (prevBearing !== null) {
      let delta = curBearing - prevBearing;
      delta = ((delta + 540) % 360) - 180;
      if (Math.abs(delta) >= 32) {
        pushContinue(segStart, i - 1, currentRoad);
        const isRight = delta > 0;
        steps.push({
          label: nextRoad
            ? `${isRight ? 'Turn right' : 'Turn left'} onto ${nextRoad}`
            : isRight
              ? 'Turn right'
              : 'Turn left',
          distance: d,
          startIndex: i - 1,
          endIndex: i,
          type: isRight ? 'turn-right' : 'turn-left',
        });
        prevBearing = curBearing;
        segStart = i;
        segDist = 0;
        currentRoad = nextRoad;
        continue;
      }
    }

    if (nextRoad && nextRoad !== currentRoad) {
      if (currentRoad) {
        pushContinue(segStart, i - 1, currentRoad);
        segStart = i - 1;
      }
      currentRoad = nextRoad;
    }
    segDist += d;
    prevBearing = curBearing;
  }

  pushContinue(segStart, coords.length - 1, currentRoad);
  steps.push({
    label: 'Arrive at destination',
    distance: 0,
    startIndex: coords.length - 1,
    endIndex: coords.length - 1,
    type: 'arrive',
  });
  return steps;
}

export function computeAStarRoute(
  rd: RoadGraphData,
  startLat: number,
  startLng: number,
  endLat: number,
  endLng: number
): ComputedRoute | null {
  const t0 = performance.now();
  const sSnap = findNearestRoadSnap(rd, startLat, startLng);
  const eSnap = findNearestRoadSnap(rd, endLat, endLng);
  if (!sSnap || !eSnap) return null;

  // Same contracted edge fast path
  if (sSnap.edge === eSnap.edge) {
    const { lats, lons } = getEdgeCoords(rd, sSnap.edge);
    const roadName = rd.names[rd.edgeNameId[sSnap.edge]] || '';
    const coords: [number, number][] = [];
    const segNames: string[] = [];
    const stepDir = sSnap.vIdx <= eSnap.vIdx ? 1 : -1;
    let dist = 0;
    for (let i = sSnap.vIdx; i !== eSnap.vIdx + stepDir; i += stepDir) {
      if (coords.length > 0) {
        const prev = coords[coords.length - 1];
        dist += haversineMeters(prev[0], prev[1], lats[i], lons[i]);
        segNames.push(roadName);
      }
      coords.push([lats[i], lons[i]]);
    }
    if (coords.length < 2) {
      coords.push([eSnap.lat, eSnap.lng]);
      segNames.push(roadName);
    }
    return {
      coords,
      segNames,
      distance: dist,
      expanded: 0,
      ms: performance.now() - t0,
      steps: buildDirections(coords, segNames),
    };
  }

  const N = rd.nodeCount;
  const TARGET_ID = N;
  const gScore = new Float64Array(N + 1).fill(Infinity);
  const prevNode = new Int32Array(N + 1).fill(-1);
  const prevEdge = new Int32Array(N + 1).fill(-1);
  const closed = new Uint8Array(N + 1);
  const heap = new FastMinHeap(1024);

  const heuristic = (nodeId: number) =>
    nodeId === TARGET_ID
      ? 0
      : haversineMeters(
          rd.nodeLat[nodeId] / COORD_SCALE,
          rd.nodeLon[nodeId] / COORD_SCALE,
          eSnap.lat,
          eSnap.lng
        );

  const seedNode = (nodeId: number, gVal: number) => {
    if (gVal < gScore[nodeId]) {
      gScore[nodeId] = gVal;
      prevNode[nodeId] = -2;
      prevEdge[nodeId] = sSnap.edge;
      heap.push(nodeId, gVal + heuristic(nodeId));
    }
  };
  seedNode(sSnap.fromNode, sSnap.distFrom);
  if (sSnap.toNode !== sSnap.fromNode) {
    seedNode(sSnap.toNode, sSnap.distTo);
  }

  let expanded = 0;
  while (heap.length > 0) {
    const u = heap.pop();
    if (closed[u]) continue;
    closed[u] = 1;
    expanded++;
    if (u === TARGET_ID) break;

    const gu = gScore[u];
    if (u === eSnap.fromNode) {
      const gT = gu + eSnap.distFrom;
      if (gT < gScore[TARGET_ID]) {
        gScore[TARGET_ID] = gT;
        prevNode[TARGET_ID] = u;
        prevEdge[TARGET_ID] = eSnap.edge;
        heap.push(TARGET_ID, gT);
      }
    }
    if (u === eSnap.toNode) {
      const gT = gu + eSnap.distTo;
      if (gT < gScore[TARGET_ID]) {
        gScore[TARGET_ID] = gT;
        prevNode[TARGET_ID] = u;
        prevEdge[TARGET_ID] = eSnap.edge;
        heap.push(TARGET_ID, gT);
      }
    }

    for (let p = rd.adjHead[u]; p < rd.adjHead[u + 1]; p++) {
      const v = rd.adjTo[p];
      if (closed[v]) continue;
      const e = rd.adjEdge[p];
      const nextG = gu + rd.edgeDist[e];
      if (nextG < gScore[v]) {
        gScore[v] = nextG;
        prevNode[v] = u;
        prevEdge[v] = e;
        heap.push(v, nextG + heuristic(v));
      }
    }
  }

  if (!Number.isFinite(gScore[TARGET_ID])) return null;

  const pathSteps: Array<{ from: number; to: number; edge: number }> = [];
  let cur = TARGET_ID;
  while (cur !== -2 && cur !== -1) {
    pathSteps.push({ from: prevNode[cur], to: cur, edge: prevEdge[cur] });
    cur = prevNode[cur];
  }
  pathSteps.reverse();

  const coords: [number, number][] = [];
  const segNames: string[] = [];
  const append = (lat: number, lng: number, roadName: string) => {
    if (coords.length > 0) {
      const prev = coords[coords.length - 1];
      if (Math.abs(prev[0] - lat) < 1e-7 && Math.abs(prev[1] - lng) < 1e-7) return;
      segNames.push(roadName);
    }
    coords.push([lat, lng]);
  };

  for (let i = 0; i < pathSteps.length; i++) {
    const seg = pathSteps[i];
    const roadName = rd.names[rd.edgeNameId[seg.edge]] || '';
    const { lats, lons, len } = getEdgeCoords(rd, seg.edge);

    if (i === 0) {
      const forward = seg.to === rd.edgeTo[seg.edge];
      if (forward) {
        for (let k = sSnap.vIdx; k < len; k++) append(lats[k], lons[k], roadName);
      } else {
        for (let k = sSnap.vIdx; k >= 0; k--) append(lats[k], lons[k], roadName);
      }
    } else if (i === pathSteps.length - 1) {
      const forward = seg.from === rd.edgeFrom[seg.edge];
      if (forward) {
        for (let k = 0; k <= eSnap.vIdx; k++) append(lats[k], lons[k], roadName);
      } else {
        for (let k = len - 1; k >= eSnap.vIdx; k--) append(lats[k], lons[k], roadName);
      }
    } else {
      const forward = seg.from === rd.edgeFrom[seg.edge] && seg.to === rd.edgeTo[seg.edge];
      if (forward) {
        for (let k = 0; k < len; k++) append(lats[k], lons[k], roadName);
      } else {
        for (let k = len - 1; k >= 0; k--) append(lats[k], lons[k], roadName);
      }
    }
  }

  return {
    coords,
    segNames,
    distance: gScore[TARGET_ID],
    expanded,
    ms: performance.now() - t0,
    steps: buildDirections(coords, segNames),
  };
}

export function buildPlaceIndex(rawPlaces: unknown[][]): PlaceIndexData {
  const places: PlaceRecord[] = [];
  const grid = new Map<string, number[]>();
  const scale = 1 / PLACE_GRID_DEG;

  for (let i = 0; i < rawPlaces.length; i++) {
    const row = rawPlaces[i];
    if (!Array.isArray(row) || row.length < 3) continue;
    const name = String(row[0] || '');
    const lat = Number(row[1]) / COORD_SCALE;
    const lng = Number(row[2]) / COORD_SCALE;
    const rank = Number(row[3] ?? 4);
    const alias = row[4] ? String(row[4]) : '';
    const idx = places.length;
    places.push({
      name,
      lat,
      lng,
      rank,
      alias,
      searchName: normalizeSearchText(name),
      searchAlias: alias ? normalizeSearchText(alias) : '',
    });
    const cellKey = `${Math.floor(lat * scale)}:${Math.floor(lng * scale)}`;
    let bucket = grid.get(cellKey);
    if (!bucket) {
      bucket = [];
      grid.set(cellKey, bucket);
    }
    bucket.push(idx);
  }
  return { places, grid };
}

export function nearestPlaceName(placeIndex: PlaceIndexData, lat: number, lng: number): string | null {
  if (!placeIndex.places.length) return null;
  const scale = 1 / PLACE_GRID_DEG;
  const baseLat = Math.floor(lat * scale);
  const baseLon = Math.floor(lng * scale);
  let bestIdx = -1;
  let bestDist = Infinity;

  for (let r = 0; r <= 4; r++) {
    for (let dLat = -r; dLat <= r; dLat++) {
      for (let dLon = -r; dLon <= r; dLon++) {
        if (r > 0 && Math.abs(dLat) < r && Math.abs(dLon) < r) continue;
        const bucket = placeIndex.grid.get(`${baseLat + dLat}:${baseLon + dLon}`);
        if (!bucket) continue;
        for (let i = 0; i < bucket.length; i++) {
          const pIdx = bucket[i];
          const p = placeIndex.places[pIdx];
          const d = haversineMeters(lat, lng, p.lat, p.lng);
          if (d < bestDist) {
            bestDist = d;
            bestIdx = pIdx;
          }
        }
      }
    }
    if (bestIdx !== -1 && bestDist < 5000) break;
  }

  if (bestIdx === -1) return null;
  const bestName = placeIndex.places[bestIdx].name;
  return bestDist <= 2200 ? bestName : `Near ${bestName}`;
}

export function searchPlaces(placeIndex: PlaceIndexData, query: string, limit = 8): PlaceRecord[] {
  const q = normalizeSearchText(query);
  if (q.length < 2 || !placeIndex.places.length) return [];

  const matches: Array<{ p: PlaceRecord; tier: number; idx: number }> = [];
  for (let i = 0; i < placeIndex.places.length; i++) {
    const p = placeIndex.places[i];
    let tier = -1;
    let idx = p.searchName.indexOf(q);
    if (idx === 0) tier = 0;
    else if (idx > 0) tier = p.searchName.split(' ').some((t) => t.startsWith(q)) ? 1 : 2;
    else if (p.searchAlias) {
      idx = p.searchAlias.indexOf(q);
      if (idx === 0) tier = 0;
      else if (idx > 0) tier = p.searchAlias.split(' ').some((t) => t.startsWith(q)) ? 1 : 2;
    }
    if (tier === -1) continue;
    matches.push({ p, tier, idx });
  }

  matches.sort((a, b) => {
    if (a.tier !== b.tier) return a.tier - b.tier;
    if (a.p.rank !== b.p.rank) return a.p.rank - b.p.rank;
    if (a.idx !== b.idx) return a.idx - b.idx;
    return a.p.name.localeCompare(b.p.name);
  });

  return matches.slice(0, limit).map((m) => m.p);
}

let cachedBundlePromise: Promise<NavEngineBundle> | null = null;

export function loadMapNavData(dataBaseUrl = '/mapnav/data'): Promise<NavEngineBundle> {
  if (cachedBundlePromise) return cachedBundlePromise;

  const t0 = performance.now();
  cachedBundlePromise = Promise.all([
    fetchMaybeGzipArrayBuffer(`${dataBaseUrl}/roads.bin.gz`).then(parseRoadGraphBinary),
    fetchMaybeGzipArrayBuffer(`${dataBaseUrl}/places.json.gz`)
      .then((buf) => JSON.parse(new TextDecoder('utf-8').decode(buf)) as { p?: unknown[][] })
      .catch(() => null),
  ])
    .then(([roads, placesJson]) => {
      const placeIndex = Array.isArray(placesJson?.p)
        ? buildPlaceIndex(placesJson.p)
        : { places: [], grid: new Map<string, number[]>() };
      return {
        roads,
        placeIndex,
        stats: {
          loadMs: Math.round(performance.now() - t0),
          nodes: roads.nodeCount,
          edges: roads.edgeCount,
          places: placeIndex.places.length,
        },
      };
    })
    .catch((err) => {
      cachedBundlePromise = null;
      throw err;
    });

  return cachedBundlePromise;
}
