import fs from 'node:fs';
import path from 'node:path';
import zlib from 'node:zlib';
import { performance } from 'node:perf_hooks';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const REPO_ROOT = path.resolve(__dirname, '../..');

const SRC_DIR = path.join(REPO_ROOT, 'mapnav');
const SRC_ROADS = path.join(SRC_DIR, 'data', 'roads_major.geojson');
const SRC_PLACES = path.join(SRC_DIR, 'data', 'places.geojson');

const OUT_DIR = path.join(REPO_ROOT, 'src', 'UI', 'Nexus3PLFrontend', 'public', 'mapnav');
const OUT_DATA = path.join(OUT_DIR, 'data');

const COORD_SCALE = 1e5;
const DP_TOLERANCE_DEG = 0.00006; // ~6 m perpendicular tolerance
const MIN_COMPONENT_NODES = 5;
const MIN_COMPONENT_METERS = 500;

const HIGHWAY_CLASS = {
  motorway: 0,
  motorway_link: 0,
  trunk: 0,
  trunk_link: 0,
  primary: 1,
  primary_link: 1,
  secondary: 2,
  secondary_link: 2,
  tertiary: 3,
  tertiary_link: 3,
};

// English/Latin search aliases for major Nepali cities, corridors, and 3PL hubs.
const PLACE_ALIASES = new Map([
  ['काठमाडौं', 'Kathmandu KTM Capital Tribhuvan Hub'],
  ['काठमाडौँ', 'Kathmandu KTM Capital Tribhuvan Hub'],
  ['पोखरा', 'Pokhara PKR Gandaki'],
  ['ललितपुर', 'Lalitpur Patan'],
  ['भक्तपुर', 'Bhaktapur Bhadgaon'],
  ['विराटनगर', 'Biratnagar Morang'],
  ['बिरगंज', 'Birgunj Birganj Dry Port Parsa'],
  ['वीरगञ्ज', 'Birgunj Birganj Dry Port Parsa'],
  ['वीरगंज', 'Birgunj Birganj Dry Port Parsa'],
  ['भरतपुर', 'Bharatpur Chitwan Narayangadh'],
  ['बुटवल', 'Butwal Rupandehi'],
  ['हेटौंडा', 'Hetauda Makwanpur'],
  ['हेटौँडा', 'Hetauda Makwanpur'],
  ['धनगढी', 'Dhangadhi Kailali'],
  ['नेपालगञ्ज', 'Nepalgunj Nepalganj Banke'],
  ['नेपालगंज', 'Nepalgunj Nepalganj Banke'],
  ['इटहरी', 'Itahari Sunsari'],
  ['धरान', 'Dharan Sunsari'],
  ['भैरहवा', 'Bhairahawa Siddharthanagar Gautam Buddha'],
  ['सिद्धार्थनगर', 'Siddharthanagar Bhairahawa'],
  ['जनकपुर', 'Janakpur Dhanusha'],
  ['जनकपुरधाम', 'Janakpur Janakpurdham Dhanusha'],
  ['सिमरा', 'Simara Bara Airport'],
  ['दमक', 'Damak Jhapa'],
  ['बिर्तामोड', 'Birtamod Jhapa'],
  ['तुलसीपुर', 'Tulsipur Dang'],
  ['घोराही', 'Ghorahi Dang'],
  ['वीरेन्द्रनगर', 'Birendranagar Surkhet'],
  ['महेन्द्रनगर', 'Mahendranagar Kanchanpur Bhimdatta'],
  ['भीमदत्त', 'Bhimdatta Mahendranagar Kanchanpur'],
  ['काँकरभिट्टा', 'Kakarbhitta Jhapa Border'],
  ['काकडभिट्टा', 'Kakarbhitta Jhapa Border'],
  ['लाहान', 'Lahan Siraha'],
  ['राजविराज', 'Rajbiraj Saptari'],
  ['गौर', 'Gaur Rautahat'],
  ['मलंगवा', 'Malangwa Sarlahi'],
  ['बनेपा', 'Banepa Kavre'],
  ['धुलिखेल', 'Dhulikhel Kavre'],
  ['पनौती', 'Panauti Kavre'],
  ['कीर्तिपुर', 'Kirtipur Kathmandu'],
  ['मध्यपुर थिमी', 'Madhyapur Thimi Bhaktapur'],
  ['गोरखा', 'Gorkha'],
  ['दमौली', 'Damauli Tanahun'],
  ['वालिङ', 'Waling Syangja'],
  ['तानसेन', 'Tansen Palpa'],
  ['तौलिहवा', 'Taulihawa Kapilvastu'],
  ['गुलरिया', 'Gulariya Bardiya'],
  ['टीकापुर', 'Tikapur Kailali'],
  ['कोहलपुर', 'Kohalpur Banke'],
  ['त्रिशूली', 'Trishuli Nuwakot Bidur'],
  ['सिन्धुलीमाढी', 'Sindhulimadhi Sindhuli'],
  ['इलाम', 'Ilam'],
  ['धनकुटा', 'Dhankuta'],
]);

// Extra well-known logistics landmarks/hubs so English search works immediately in embedded nav.
const EXTRA_LOGISTICS_PLACES = [
  ['Tribhuvan International Airport (TIA)', 27.6966, 85.3591, 0, 'TIA Airport Kathmandu'],
  ['Birgunj Dry Port (ICD)', 27.0036, 84.8473, 0, 'Birgunj ICD Dry Port Customs'],
  ['Kalanki Chowk', 27.6933, 85.2814, 1, 'Kalanki Ringroad Kathmandu'],
  ['Koteshwor Chowk', 27.6756, 85.3499, 1, 'Koteshwor Ringroad Kathmandu'],
  ['Chabahil Chowk', 27.7172, 85.3474, 1, 'Chabahil Kathmandu'],
  ['Maharajgunj Chowk', 27.7376, 85.3309, 1, 'Maharajgunj Kathmandu'],
  ['Balaju Industrial District', 27.7347, 85.3029, 1, 'Balaju Industrial Area Kathmandu'],
  ['Patan Industrial Estate', 27.6588, 85.3247, 1, 'Patan Lagankhel Lalitpur'],
  ['Bhaktapur Industrial Area', 27.6716, 85.4176, 1, 'Bhaktapur Industrial'],
  ['Ratna Park', 27.7069, 85.3145, 1, 'Ratnapark Central Kathmandu'],
  ['New Road Gate', 27.7031, 85.3125, 1, 'New Road Kathmandu'],
  ['Thamel', 27.7154, 85.3123, 1, 'Thamel Kathmandu'],
  ['Balkhu Chowk', 27.6844, 85.2974, 1, 'Balkhu Ringroad Kathmandu'],
  ['Satdobato Chowk', 27.6583, 85.3256, 1, 'Satdobato Lalitpur Ringroad'],
  ['Ekantakuna', 27.6669, 85.3099, 1, 'Ekantakuna Lalitpur'],
  ['Suryabinayak', 27.6656, 85.4241, 1, 'Suryabinayak Bhaktapur'],
  ['Thankot Checkpost', 27.6915, 85.2063, 1, 'Thankot Kathmandu Entry'],
  ['Nagdhunga', 27.7124, 85.1973, 1, 'Nagdhunga Prithvi Highway'],
];

const PLACE_TYPE_RANK = {
  city: 0,
  town: 1,
  village: 2,
  hamlet: 3,
};

function encodeCoordKey(lat1e5, lon1e5) {
  return (lat1e5 + 9000000) * 40000000 + (lon1e5 + 18000000);
}

function toRad(deg) {
  return (deg * Math.PI) / 180;
}

function haversineMeters(lat1, lon1, lat2, lon2) {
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

// Point-to-segment perpendicular squared distance in degrees (fast enough for small segments in Nepal).
function perpDistSq(pLat, pLon, aLat, aLon, bLat, bLon) {
  const dx = bLon - aLon;
  const dy = bLat - aLat;
  if (dx === 0 && dy === 0) {
    const px = pLon - aLon;
    const py = pLat - aLat;
    return px * px + py * py;
  }
  let t = ((pLon - aLon) * dx + (pLat - aLat) * dy) / (dx * dx + dy * dy);
  t = Math.max(0, Math.min(1, t));
  const projLon = aLon + t * dx;
  const projLat = aLat + t * dy;
  const px = pLon - projLon;
  const py = pLat - projLat;
  return px * px + py * py;
}

function douglasPeuckerIndices(ptsLat, ptsLon, tolDeg) {
  const n = ptsLat.length;
  if (n <= 2) return ptsLat.map((_, i) => i);
  const tolSq = tolDeg * tolDeg;
  const keep = new Uint8Array(n);
  keep[0] = 1;
  keep[n - 1] = 1;
  const stack = [[0, n - 1]];

  while (stack.length) {
    const [start, end] = stack.pop();
    if (end - start <= 1) continue;
    const aLat = ptsLat[start] / COORD_SCALE;
    const aLon = ptsLon[start] / COORD_SCALE;
    const bLat = ptsLat[end] / COORD_SCALE;
    const bLon = ptsLon[end] / COORD_SCALE;
    let maxDist = -1;
    let splitIdx = -1;
    for (let i = start + 1; i < end; i++) {
      const d = perpDistSq(ptsLat[i] / COORD_SCALE, ptsLon[i] / COORD_SCALE, aLat, aLon, bLat, bLon);
      if (d > maxDist) {
        maxDist = d;
        splitIdx = i;
      }
    }
    if (maxDist > tolSq && splitIdx !== -1) {
      keep[splitIdx] = 1;
      stack.push([start, splitIdx], [splitIdx, end]);
    }
  }

  const kept = [];
  for (let i = 0; i < n; i++) {
    if (keep[i]) kept.push(i);
  }
  return kept;
}

function formatBytes(bytes) {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

function optimizeRoads() {
  const t0 = performance.now();
  const rawBuf = fs.readFileSync(SRC_ROADS);
  const geojson = JSON.parse(rawBuf.toString('utf8'));
  const tParse = performance.now();

  // Name table: index 0 is reserved for empty/unnamed.
  const nameToId = new Map();
  const nameList = [''];
  const getNameId = (rawName) => {
    const name = rawName ? String(rawName).trim() : '';
    if (!name) return 0;
    const existing = nameToId.get(name);
    if (existing !== undefined) return existing;
    if (nameList.length >= 65535) return 0;
    const id = nameList.length;
    nameToId.set(name, id);
    nameList.push(name);
    return id;
  };

  // Raw vertex storage
  const keyToVid = new Map();
  const vLat = [];
  const vLon = [];
  const getVid = (lon, lat) => {
    const lat1e5 = Math.round(lat * COORD_SCALE);
    const lon1e5 = Math.round(lon * COORD_SCALE);
    const key = encodeCoordKey(lat1e5, lon1e5);
    const existing = keyToVid.get(key);
    if (existing !== undefined) return existing;
    const id = vLat.length;
    keyToVid.set(key, id);
    vLat.push(lat1e5);
    vLon.push(lon1e5);
    return id;
  };

  // Undirected raw segments
  const segA = [];
  const segB = [];
  const segName = [];
  const segClass = [];
  const segDist = [];
  const seenSeg = new Set();

  const pushLine = (coords, nameId, hClass) => {
    let prev = -1;
    for (let i = 0; i < coords.length; i++) {
      const c = coords[i];
      if (!c || c.length < 2) continue;
      const vid = getVid(c[0], c[1]);
      if (prev !== -1 && prev !== vid) {
        const lo = prev < vid ? prev : vid;
        const hi = prev < vid ? vid : prev;
        // Deduplicate exact identical undirected segments using BigInt-free string key.
        const pairKey = `${lo}:${hi}`;
        if (!seenSeg.has(pairKey)) {
          seenSeg.add(pairKey);
          segA.push(prev);
          segB.push(vid);
          segName.push(nameId);
          segClass.push(hClass);
          segDist.push(
            haversineMeters(
              vLat[prev] / COORD_SCALE,
              vLon[prev] / COORD_SCALE,
              vLat[vid] / COORD_SCALE,
              vLon[vid] / COORD_SCALE
            )
          );
        }
      }
      prev = vid;
    }
  };

  for (const feature of geojson.features) {
    const geom = feature?.geometry;
    if (!geom) continue;
    const props = feature.properties || {};
    const rawName = props.name || props.ref || '';
    const nameId = getNameId(rawName);
    const hClass = HIGHWAY_CLASS[props.highway] ?? 4;
    if (geom.type === 'LineString') {
      pushLine(geom.coordinates, nameId, hClass);
    } else if (geom.type === 'MultiLineString') {
      for (const line of geom.coordinates) {
        pushLine(line, nameId, hClass);
      }
    }
  }

  const rawVertexCount = vLat.length;
  const rawSegCount = segA.length;

  // Build CSR adjacency over raw segments
  const deg = new Int32Array(rawVertexCount);
  for (let s = 0; s < rawSegCount; s++) {
    deg[segA[s]]++;
    deg[segB[s]]++;
  }
  const adjHead = new Int32Array(rawVertexCount + 1);
  for (let v = 0; v < rawVertexCount; v++) {
    adjHead[v + 1] = adjHead[v] + deg[v];
  }
  const adjSeg = new Int32Array(rawSegCount * 2);
  const adjTo = new Int32Array(rawSegCount * 2);
  const cursor = new Int32Array(rawVertexCount);
  cursor.set(adjHead.subarray(0, rawVertexCount));
  for (let s = 0; s < rawSegCount; s++) {
    const a = segA[s];
    const b = segB[s];
    const pa = cursor[a]++;
    adjSeg[pa] = s;
    adjTo[pa] = b;
    const pb = cursor[b]++;
    adjSeg[pb] = s;
    adjTo[pb] = a;
  }

  // Mark junction vertices: degree != 2, or incident segments differ in name or highway class.
  const isJunction = new Uint8Array(rawVertexCount);
  for (let v = 0; v < rawVertexCount; v++) {
    if (deg[v] !== 2) {
      isJunction[v] = 1;
      continue;
    }
    const s0 = adjSeg[adjHead[v]];
    const s1 = adjSeg[adjHead[v] + 1];
    if (segName[s0] !== segName[s1] || segClass[s0] !== segClass[s1]) {
      isJunction[v] = 1;
    }
  }

  // Contract degree-2 chains into edges
  const visitedSeg = new Uint8Array(rawSegCount);
  const rawEdges = []; // { fromVid, toVid, dist, nameId, hClass, ptsLat, ptsLon }

  const walkChain = (startVid, firstSeg) => {
    const chainLat = [vLat[startVid]];
    const chainLon = [vLon[startVid]];
    let totalDist = 0;
    let curSeg = firstSeg;
    let curVid = startVid;
    const nameId = segName[firstSeg];
    const hClass = segClass[firstSeg];

    while (true) {
      visitedSeg[curSeg] = 1;
      const nextVid = segA[curSeg] === curVid ? segB[curSeg] : segA[curSeg];
      totalDist += segDist[curSeg];
      chainLat.push(vLat[nextVid]);
      chainLon.push(vLon[nextVid]);
      curVid = nextVid;

      if (isJunction[curVid]) break;

      // Pick the other unvisited segment at degree-2 vertex curVid
      const hStart = adjHead[curVid];
      const s0 = adjSeg[hStart];
      const s1 = adjSeg[hStart + 1];
      const nextSeg = s0 === curSeg ? s1 : s0;
      if (visitedSeg[nextSeg]) break;
      curSeg = nextSeg;
    }

    return { fromVid: startVid, toVid: curVid, dist: totalDist, nameId, hClass, chainLat, chainLon };
  };

  for (let v = 0; v < rawVertexCount; v++) {
    if (!isJunction[v]) continue;
    for (let p = adjHead[v]; p < adjHead[v + 1]; p++) {
      const s = adjSeg[p];
      if (!visitedSeg[s]) {
        rawEdges.push(walkChain(v, s));
      }
    }
  }

  // Handle pure degree-2 closed loops (no junctions)
  for (let s = 0; s < rawSegCount; s++) {
    if (visitedSeg[s]) continue;
    const startVid = segA[s];
    isJunction[startVid] = 1;
    const edge = walkChain(startVid, s);
    // Split closed loop at midpoint if possible so it forms 2 clean edges instead of a self-loop.
    if (edge.fromVid === edge.toVid && edge.chainLat.length >= 4) {
      const mid = Math.floor(edge.chainLat.length / 2);
      const latA = edge.chainLat.slice(0, mid + 1);
      const lonA = edge.chainLon.slice(0, mid + 1);
      const latB = edge.chainLat.slice(mid);
      const lonB = edge.chainLon.slice(mid);
      let dA = 0;
      for (let i = 1; i < latA.length; i++) {
        dA += haversineMeters(latA[i - 1] / COORD_SCALE, lonA[i - 1] / COORD_SCALE, latA[i] / COORD_SCALE, lonA[i] / COORD_SCALE);
      }
      let dB = 0;
      for (let i = 1; i < latB.length; i++) {
        dB += haversineMeters(latB[i - 1] / COORD_SCALE, lonB[i - 1] / COORD_SCALE, latB[i] / COORD_SCALE, lonB[i] / COORD_SCALE);
      }
      const midKey = encodeCoordKey(latA[mid], lonA[mid]);
      const midVid = keyToVid.get(midKey);
      rawEdges.push({ fromVid: startVid, toVid: midVid, dist: dA, nameId: edge.nameId, hClass: edge.hClass, chainLat: latA, chainLon: lonA });
      rawEdges.push({ fromVid: midVid, toVid: startVid, dist: dB, nameId: edge.nameId, hClass: edge.hClass, chainLat: latB, chainLon: lonB });
    } else {
      rawEdges.push(edge);
    }
  }

  // Remap raw junction vids to compact node IDs 0..N-1
  const vidToNode = new Int32Array(rawVertexCount).fill(-1);
  let tempNodeCount = 0;
  for (const e of rawEdges) {
    if (vidToNode[e.fromVid] === -1) vidToNode[e.fromVid] = tempNodeCount++;
    if (vidToNode[e.toVid] === -1) vidToNode[e.toVid] = tempNodeCount++;
  }

  // Union-Find to drop tiny isolated stubs (< 5 nodes AND < 500 m total road length)
  const parent = new Int32Array(tempNodeCount);
  const compNodes = new Int32Array(tempNodeCount);
  const compMeters = new Float64Array(tempNodeCount);
  for (let i = 0; i < tempNodeCount; i++) {
    parent[i] = i;
    compNodes[i] = 1;
  }
  const find = (x) => {
    while (parent[x] !== x) {
      parent[x] = parent[parent[x]];
      x = parent[x];
    }
    return x;
  };
  for (const e of rawEdges) {
    const a = find(vidToNode[e.fromVid]);
    const b = find(vidToNode[e.toVid]);
    if (a !== b) {
      if (compNodes[a] < compNodes[b]) {
        parent[a] = b;
        compNodes[b] += compNodes[a];
        compMeters[b] += compMeters[a] + e.dist;
      } else {
        parent[b] = a;
        compNodes[a] += compNodes[b];
        compMeters[a] += compMeters[b] + e.dist;
      }
    } else {
      compMeters[a] += e.dist;
    }
  }

  const finalVidToNode = new Int32Array(rawVertexCount).fill(-1);
  const nodeLat = [];
  const nodeLon = [];
  const getFinalNode = (vid) => {
    const existing = finalVidToNode[vid];
    if (existing !== -1) return existing;
    const id = nodeLat.length;
    finalVidToNode[vid] = id;
    nodeLat.push(vLat[vid]);
    nodeLon.push(vLon[vid]);
    return id;
  };

  const edgeFrom = [];
  const edgeTo = [];
  const edgeDist = [];
  const edgeNameId = [];
  const edgeClass = [];
  const edgeGeomOffset = [0];
  const geomLat = [];
  const geomLon = [];
  const usedNameIds = new Set([0]);

  let droppedEdges = 0;
  let totalKeptGeom = 0;
  let totalOrigGeom = 0;
  const keptComps = new Set();

  for (const e of rawEdges) {
    const root = find(vidToNode[e.fromVid]);
    if (compNodes[root] < MIN_COMPONENT_NODES && compMeters[root] < MIN_COMPONENT_METERS) {
      droppedEdges++;
      continue;
    }
    keptComps.add(root);
    const from = getFinalNode(e.fromVid);
    const to = getFinalNode(e.toVid);
    edgeFrom.push(from);
    edgeTo.push(to);
    edgeDist.push(Math.max(1, Math.round(e.dist)));
    edgeNameId.push(e.nameId);
    edgeClass.push(e.hClass);
    usedNameIds.add(e.nameId);

    totalOrigGeom += Math.max(0, e.chainLat.length - 2);
    const keptIdx = douglasPeuckerIndices(e.chainLat, e.chainLon, DP_TOLERANCE_DEG);
    // Store ONLY intermediate points (exclude first and last, which are nodeLat/nodeLon[from/to]).
    for (let k = 1; k < keptIdx.length - 1; k++) {
      const idx = keptIdx[k];
      geomLat.push(e.chainLat[idx]);
      geomLon.push(e.chainLon[idx]);
    }
    totalKeptGeom += Math.max(0, keptIdx.length - 2);
    edgeGeomOffset.push(geomLat.length);
  }

  // Re-compact name table to only used names
  const oldToNewName = new Uint16Array(nameList.length);
  const finalNames = [''];
  for (let id = 1; id < nameList.length; id++) {
    if (usedNameIds.has(id)) {
      oldToNewName[id] = finalNames.length;
      finalNames.push(nameList[id]);
    }
  }
  for (let i = 0; i < edgeNameId.length; i++) {
    edgeNameId[i] = oldToNewName[edgeNameId[i]];
  }

  const nodeCount = nodeLat.length;
  const edgeCount = edgeFrom.length;
  const geomCount = geomLat.length;
  const nameTableBuf = Buffer.from(finalNames.join('\0'), 'utf8');

  // Compute aligned binary layout (N3RG v1)
  const align4 = (n) => (n + 3) & ~3;
  let offset = 24; // header
  const offNodeLat = offset; offset += nodeCount * 4;
  const offNodeLon = offset; offset += nodeCount * 4;
  const offEdgeFrom = offset; offset += edgeCount * 4;
  const offEdgeTo = offset; offset += edgeCount * 4;
  const offEdgeDist = offset; offset += edgeCount * 4;
  const offEdgeName = offset; offset += align4(edgeCount * 2);
  const offEdgeClass = offset; offset += align4(edgeCount);
  const offEdgeGeomOff = offset; offset += (edgeCount + 1) * 4;
  const offGeomLat = offset; offset += geomCount * 4;
  const offGeomLon = offset; offset += geomCount * 4;
  const offNames = offset; offset += nameTableBuf.length;

  const bin = Buffer.alloc(offset);
  bin.write('N3RG', 0, 'ascii');
  bin.writeUInt32LE(1, 4);
  bin.writeUInt32LE(nodeCount, 8);
  bin.writeUInt32LE(edgeCount, 12);
  bin.writeUInt32LE(geomCount, 16);
  bin.writeUInt32LE(nameTableBuf.length, 20);

  new Int32Array(bin.buffer, bin.byteOffset + offNodeLat, nodeCount).set(nodeLat);
  new Int32Array(bin.buffer, bin.byteOffset + offNodeLon, nodeCount).set(nodeLon);
  new Uint32Array(bin.buffer, bin.byteOffset + offEdgeFrom, edgeCount).set(edgeFrom);
  new Uint32Array(bin.buffer, bin.byteOffset + offEdgeTo, edgeCount).set(edgeTo);
  new Uint32Array(bin.buffer, bin.byteOffset + offEdgeDist, edgeCount).set(edgeDist);
  new Uint16Array(bin.buffer, bin.byteOffset + offEdgeName, edgeCount).set(edgeNameId);
  new Uint8Array(bin.buffer, bin.byteOffset + offEdgeClass, edgeCount).set(edgeClass);
  new Uint32Array(bin.buffer, bin.byteOffset + offEdgeGeomOff, edgeCount + 1).set(edgeGeomOffset);
  new Int32Array(bin.buffer, bin.byteOffset + offGeomLat, geomCount).set(geomLat);
  new Int32Array(bin.buffer, bin.byteOffset + offGeomLon, geomCount).set(geomLon);
  nameTableBuf.copy(bin, offNames);

  const gz = zlib.gzipSync(bin, { level: 9 });
  fs.writeFileSync(path.join(OUT_DATA, 'roads.bin.gz'), gz);

  const tDone = performance.now();
  return {
    rawBytes: rawBuf.length,
    binBytes: bin.length,
    gzBytes: gz.length,
    rawVertices: rawVertexCount,
    rawSegments: rawSegCount,
    nodeCount,
    edgeCount,
    droppedEdges,
    keptComponents: keptComps.size,
    origIntermediatePoints: totalOrigGeom,
    keptIntermediatePoints: totalKeptGeom,
    uniqueNames: finalNames.length - 1,
    parseMs: Math.round(tParse - t0),
    totalMs: Math.round(tDone - t0),
  };
}

function optimizePlaces() {
  const t0 = performance.now();
  const rawBuf = fs.readFileSync(SRC_PLACES);
  const geojson = JSON.parse(rawBuf.toString('utf8'));

  const out = [];
  const seenKey = new Set();

  for (const [name, lat, lon, rank, alias] of EXTRA_LOGISTICS_PLACES) {
    const lat1e5 = Math.round(lat * COORD_SCALE);
    const lon1e5 = Math.round(lon * COORD_SCALE);
    out.push([name, lat1e5, lon1e5, rank, alias]);
    seenKey.add(`${name.toLowerCase()}:${Math.round(lat * 100)}:${Math.round(lon * 100)}`);
  }

  for (const feature of geojson.features) {
    const coords = feature?.geometry?.coordinates;
    if (!coords || coords.length < 2) continue;
    const lon = Number(coords[0]);
    const lat = Number(coords[1]);
    if (!Number.isFinite(lat) || !Number.isFinite(lon)) continue;
    const props = feature.properties || {};
    const name = String(props['name:en'] || props.name_en || props.name || '').trim();
    if (!name) continue;
    const rank = PLACE_TYPE_RANK[props.place] ?? 4;
    const lat1e5 = Math.round(lat * COORD_SCALE);
    const lon1e5 = Math.round(lon * COORD_SCALE);
    const alias = PLACE_ALIASES.get(name) || '';
    const key = `${name.toLowerCase()}:${Math.round(lat * 100)}:${Math.round(lon * 100)}`;
    if (seenKey.has(key)) continue;
    seenKey.add(key);
    out.push(alias ? [name, lat1e5, lon1e5, rank, alias] : [name, lat1e5, lon1e5, rank]);
  }

  // Sort by rank first (cities -> towns -> villages -> hamlets) for instant search ranking.
  out.sort((a, b) => a[3] - b[3] || a[0].localeCompare(b[0]));

  const jsonBuf = Buffer.from(JSON.stringify({ v: 1, p: out }), 'utf8');
  const gz = zlib.gzipSync(jsonBuf, { level: 9 });
  fs.writeFileSync(path.join(OUT_DATA, 'places.json.gz'), gz);

  const tDone = performance.now();
  return {
    rawBytes: rawBuf.length,
    jsonBytes: jsonBuf.length,
    gzBytes: gz.length,
    placeCount: out.length,
    totalMs: Math.round(tDone - t0),
  };
}

fs.mkdirSync(OUT_DATA, { recursive: true });
const roadStats = optimizeRoads();
const placeStats = optimizePlaces();

console.log('=== Nexus3PL MapNav Optimization Complete ===');
console.log('Roads:', {
  raw: formatBytes(roadStats.rawBytes),
  binary: formatBytes(roadStats.binBytes),
  gzip: formatBytes(roadStats.gzBytes),
  ratio: `${((1 - roadStats.gzBytes / roadStats.rawBytes) * 100).toFixed(1)}% smaller`,
  rawVertices: roadStats.rawVertices,
  contractedNodes: roadStats.nodeCount,
  rawSegments: roadStats.rawSegments,
  contractedEdges: roadStats.edgeCount,
  droppedStubEdges: roadStats.droppedEdges,
  keptComponents: roadStats.keptComponents,
  intermediatePoints: `${roadStats.origIntermediatePoints} -> ${roadStats.keptIntermediatePoints}`,
  uniqueNames: roadStats.uniqueNames,
  buildMs: roadStats.totalMs,
});
console.log('Places:', {
  raw: formatBytes(placeStats.rawBytes),
  json: formatBytes(placeStats.jsonBytes),
  gzip: formatBytes(placeStats.gzBytes),
  ratio: `${((1 - placeStats.gzBytes / placeStats.rawBytes) * 100).toFixed(1)}% smaller`,
  placeCount: placeStats.placeCount,
  buildMs: placeStats.totalMs,
});
console.log(
  `Total payload: ${formatBytes(roadStats.rawBytes + placeStats.rawBytes)} -> ${formatBytes(roadStats.gzBytes + placeStats.gzBytes)} gzipped (excluded 91.7 MB unused layers)`
);
