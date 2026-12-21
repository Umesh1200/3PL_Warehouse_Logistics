/**
 * Concept D — Strictly Facility-Scoped Deterministic Synthetic Fixtures
 * Switching FAC-KTM1 (Kathmandu, NP) ↔ FAC-ORD1 (Chicago, US) updates KPIs,
 * exceptions, inventory, receiving, charts, queues, currency, timezone & dates.
 * Zero Chicago exceptions ever appear under Kathmandu (and vice versa).
 */

export const FACILITIES = {
  'FAC-KTM1': {
    id: 'FAC-KTM1',
    code: 'FAC-KTM1',
    name: 'Kathmandu Fulfillment',
    city: 'Kathmandu',
    country: 'Nepal',
    countryCode: 'NP',
    timezone: 'Asia/Kathmandu',
    tzShort: 'NPT',
    currency: 'NPR',
    shift: 'Shift B · Evening (14:00–22:00)',
    localDate: '2026-12-20',
    dualDate: '2083-09-05 BS',
    localTime: '19:45 NPT',
    lastSync: '2m ago',
    lastSuccessSync: '19:43 NPT',
    lastRefreshAttempt: '19:45 NPT',
    analyticsByPeriod: {
      '7d': {
        label: 'Last 7 days',
        totalThroughput: '6,410 units',
        avgSla: '97.8%',
        avgTurnDays: '19.4 d',
        series: [
          { hour: 'D-6', actual: 840, planned: 850 }, { hour: 'D-5', actual: 910, planned: 880 },
          { hour: 'D-4', actual: 965, planned: 900 }, { hour: 'D-3', actual: 880, planned: 900 },
          { hour: 'D-2', actual: 945, planned: 920 }, { hour: 'D-1', actual: 956, planned: 930 },
          { hour: 'Today', actual: 914, planned: 900 },
        ],
        categories: [
          { category: 'Cold-Chain Dairy', skus: 14, turnDays: 10.4, fillPct: 87, slaPct: 98.8, variance: 11200 },
          { category: 'Specialty Tea & Dry', skus: 28, turnDays: 22.8, fillPct: 75, slaPct: 99.2, variance: 5400 },
          { category: 'High-Altitude Spices', skus: 11, turnDays: 18.2, fillPct: 69, slaPct: 97.9, variance: 3100 },
          { category: 'Consumer Electronics', skus: 19, turnDays: 28.5, fillPct: 65, slaPct: 96.4, variance: -4200 },
          { category: 'Artisan Textiles', skus: 16, turnDays: 36.1, fillPct: 57, slaPct: 95.8, variance: -2600 },
        ],
      },
      '30d': {
        label: 'Last 30 days',
        totalThroughput: '27,840 units',
        avgSla: '97.3%',
        avgTurnDays: '25.1 d',
        series: [
          { hour: 'W1', actual: 6520, planned: 6400 }, { hour: 'W2', actual: 7110, planned: 6900 },
          { hour: 'W3', actual: 6980, planned: 7000 }, { hour: 'W4', actual: 7230, planned: 7100 },
        ],
        categories: [
          { category: 'Cold-Chain Dairy', skus: 14, turnDays: 11.2, fillPct: 86, slaPct: 98.4, variance: 42500 },
          { category: 'Specialty Tea & Dry', skus: 28, turnDays: 24.5, fillPct: 74, slaPct: 99.1, variance: 18200 },
          { category: 'High-Altitude Spices', skus: 11, turnDays: 19.8, fillPct: 68, slaPct: 97.6, variance: 11400 },
          { category: 'Consumer Electronics', skus: 19, turnDays: 31.0, fillPct: 64, slaPct: 96.2, variance: -14800 },
          { category: 'Artisan Textiles', skus: 16, turnDays: 39.2, fillPct: 58, slaPct: 95.4, variance: -9600 },
        ],
      },
      '90d': {
        label: 'Last 90 days',
        totalThroughput: '81,260 units',
        avgSla: '96.9%',
        avgTurnDays: '26.8 d',
        series: [
          { hour: 'Oct', actual: 25400, planned: 25000 }, { hour: 'Nov', actual: 28020, planned: 27500 },
          { hour: 'Dec', actual: 27840, planned: 27400 },
        ],
        categories: [
          { category: 'Cold-Chain Dairy', skus: 14, turnDays: 12.1, fillPct: 84, slaPct: 98.1, variance: 118400 },
          { category: 'Specialty Tea & Dry', skus: 28, turnDays: 25.9, fillPct: 73, slaPct: 98.9, variance: 51600 },
          { category: 'High-Altitude Spices', skus: 11, turnDays: 21.4, fillPct: 66, slaPct: 97.1, variance: 29800 },
          { category: 'Consumer Electronics', skus: 19, turnDays: 33.4, fillPct: 62, slaPct: 95.8, variance: -39200 },
          { category: 'Artisan Textiles', skus: 16, turnDays: 41.0, fillPct: 56, slaPct: 94.9, variance: -24100 },
        ],
      },
    },
    healthScore: 94,
    kpis: {
      inbound: { value: 486, unit: 'units', target: 520, delta: '+6.4%', deltaNote: 'vs prior shift' },
      putaway: { value: 412, unit: 'lines', target: 440, delta: '93.6%', deltaNote: 'on-time SLA' },
      picking: { value: 914, unit: 'units', target: 900, delta: '+1.6%', deltaNote: 'vs plan (112 UPH)' },
      packed: { value: 835, unit: 'cartons', target: 860, delta: '3 cutoffs', deltaNote: 'remaining today' },
      utilization: { value: 78.4, unit: '%', target: 85, delta: '6.2%', deltaNote: 'cold-chain fill' },
      costToServe: { value: 'NPR 18.40', unit: '/order', delta: '-2.1%', deltaNote: 'advisory partition' },
    },
    hourly: [
      { hour: '14:00', actual: 118, planned: 110, inbound: 62, outbound: 56 },
      { hour: '15:00', actual: 142, planned: 135, inbound: 74, outbound: 68 },
      { hour: '16:00', actual: 164, planned: 150, inbound: 78, outbound: 86 },
      { hour: '17:00', actual: 138, planned: 145, inbound: 60, outbound: 78 },
      { hour: '18:00', actual: 171, planned: 155, inbound: 84, outbound: 87 },
      { hour: '19:00', actual: 181, planned: 160, inbound: 89, outbound: 92 },
    ],
    exceptions: [
      { id: 'EX-K1', priority: 'Critical', type: 'Expiry risk', target: 'APX-GELATO-VANILLA-1L · LOT-APX-GEL26', meta: '420 EA inside 60-day cold-chain window · C1-A01-R02-L1-B01', age: '14m', sla: 'Due in 2h', action: 'Inspect lot', route: 'inventory' },
      { id: 'EX-K2', priority: 'High', type: 'ASN closeout', target: 'ASN-2026-1220-014 · DOOR-02', meta: '1 line remaining (80 EA olive oil) · Ilam Cooperative', age: '42m', sla: 'Cutoff 21:00', action: 'Open receiving', route: 'receiving' },
      { id: 'EX-K3', priority: 'Medium', type: 'Pick backlog', target: 'Wave WV-KTM-882 · Cold Zone C1', meta: '18 lines awaiting RF allocation', age: '29m', sla: 'Monitor', action: 'View stock', route: 'inventory' },
    ],
    pipeline: [
      { id: 'receiving', stage: 'Receiving', queue: '3 ASNs', wait: '18m avg', state: 'Normal', tone: 'success', detail: 'Doors DOOR-01 and DOOR-02 active; cold-chain intake prioritized.' },
      { id: 'putaway', stage: 'Putaway', queue: '24 pallets', wait: '22m avg', state: 'Normal', tone: 'success', detail: '2 operators assigned to ambient aisle A04 and cold zone C1.' },
      { id: 'picking', stage: 'Picking', queue: '42 lines', wait: '36m avg', state: 'Attention', tone: 'warning', detail: 'Evening express cutoff clustering in Cold Zone C1.' },
      { id: 'packing', stage: 'Packing', queue: '19 cartons', wait: '14m avg', state: 'Normal', tone: 'success', detail: '3 packing benches active; label printer queue healthy.' },
      { id: 'dispatch', stage: 'Dispatch', queue: '6 loads', wait: '11m avg', state: 'Normal', tone: 'success', detail: 'Pokhara and Biratnagar linehaul carriers checked in.' },
    ],
    receiving: {
      asnNumber: 'ASN-2026-1220-014',
      supplier: 'Ilam Highland Tea & Dairy Cooperative',
      clientName: 'Himalayan Specialty Export & Cold-Storage Pvt. Ltd.',
      dock: 'DOOR-02 (Cold-Chain Intake)',
      status: 'In Progress',
      lines: [
        { id: 'RK-1', sku: 'APX-GELATO-VANILLA-1L-COLDCHAIN-RESERVE', barcode: '8901234560012', desc: 'Artisan Vanilla Bean Gelato 1L Cold-Chain Reserve Tub', expected: 120, received: 96, damaged: 2, lot: 'LOT-APX-GEL26-R', expiry: '2027-06-30', loc: 'C1-A01-R02-L1-B01', uom: 'EA' },
        { id: 'RK-2', sku: 'HSE-ILAM-ORTHODOX-TEA-250G', barcode: '8901234560029', desc: 'Himalayan Specialty Ilam First Flush Orthodox Tea 250g', expected: 200, received: 200, damaged: 0, lot: 'LOT-HSE-2612B', expiry: '2028-08-31', loc: 'A1-A04-R01-L1-B02', uom: 'CS' },
        { id: 'RK-3', sku: 'APX-PREM-OLIVE-OIL-500ML', barcode: '8901234560067', desc: 'Extra Virgin Cold-Pressed Mediterranean Olive Oil 500ml', expected: 80, received: 0, damaged: 0, lot: 'LOT-OLV-042', expiry: '2027-12-15', loc: 'RCV-D1-S01', uom: 'EA' },
      ],
    },
    categories: [
      { category: 'Cold-Chain Dairy', skus: 14, turnDays: 11.2, fillPct: 86, slaPct: 98.4, variance: 42500 },
      { category: 'Specialty Tea & Dry', skus: 28, turnDays: 24.5, fillPct: 74, slaPct: 99.1, variance: 18200 },
      { category: 'High-Altitude Spices', skus: 11, turnDays: 19.8, fillPct: 68, slaPct: 97.6, variance: 11400 },
      { category: 'Consumer Electronics', skus: 19, turnDays: 31.0, fillPct: 64, slaPct: 96.2, variance: -14800 },
      { category: 'Artisan Textiles', skus: 16, turnDays: 39.2, fillPct: 58, slaPct: 95.4, variance: -9600 },
    ],
  },

  'FAC-ORD1': {
    id: 'FAC-ORD1',
    code: 'FAC-ORD1',
    name: 'Chicago Central Hub',
    city: 'Chicago',
    country: 'United States',
    countryCode: 'US',
    timezone: 'America/Chicago',
    tzShort: 'CST',
    currency: 'USD',
    shift: 'Shift A · Day (06:00–14:00)',
    localDate: '2026-12-20',
    dualDate: 'Gregorian',
    localTime: '08:15 CST',
    lastSync: '1m ago',
    lastSuccessSync: '08:14 CST',
    lastRefreshAttempt: '08:15 CST',
    analyticsByPeriod: {
      '7d': {
        label: 'Last 7 days',
        totalThroughput: '17,420 units',
        avgSla: '98.6%',
        avgTurnDays: '18.2 d',
        series: [
          { hour: 'D-6', actual: 2380, planned: 2350 }, { hour: 'D-5', actual: 2510, planned: 2450 },
          { hour: 'D-4', actual: 2620, planned: 2500 }, { hour: 'D-3', actual: 2410, planned: 2450 },
          { hour: 'D-2', actual: 2490, planned: 2480 }, { hour: 'D-1', actual: 2550, planned: 2520 },
          { hour: 'Today', actual: 2460, planned: 2400 },
        ],
        categories: [
          { category: 'Pharma Cold-Storage', skus: 18, turnDays: 8.1, fillPct: 92, slaPct: 99.7, variance: 4800 },
          { category: 'Consumer Electronics', skus: 34, turnDays: 21.0, fillPct: 80, slaPct: 98.4, variance: 2600 },
          { category: 'Specialty Coffee', skus: 21, turnDays: 15.8, fillPct: 83, slaPct: 99.1, variance: 1540 },
          { category: 'Retail Apparel', skus: 45, turnDays: 35.4, fillPct: 71, slaPct: 96.8, variance: -1180 },
        ],
      },
      '30d': {
        label: 'Last 30 days',
        totalThroughput: '73,650 units',
        avgSla: '98.3%',
        avgTurnDays: '21.4 d',
        series: [
          { hour: 'W1', actual: 17850, planned: 17600 }, { hour: 'W2', actual: 18940, planned: 18500 },
          { hour: 'W3', actual: 18210, planned: 18400 }, { hour: 'W4', actual: 18650, planned: 18600 },
        ],
        categories: [
          { category: 'Pharma Cold-Storage', skus: 18, turnDays: 8.6, fillPct: 91, slaPct: 99.6, variance: 18400 },
          { category: 'Consumer Electronics', skus: 34, turnDays: 22.4, fillPct: 79, slaPct: 98.2, variance: 9200 },
          { category: 'Specialty Coffee', skus: 21, turnDays: 16.5, fillPct: 82, slaPct: 99.0, variance: 6150 },
          { category: 'Retail Apparel', skus: 45, turnDays: 38.0, fillPct: 72, slaPct: 96.4, variance: -4320 },
        ],
      },
      '90d': {
        label: 'Last 90 days',
        totalThroughput: '216,400 units',
        avgSla: '98.0%',
        avgTurnDays: '22.9 d',
        series: [
          { hour: 'Oct', actual: 69100, planned: 68500 }, { hour: 'Nov', actual: 73650, planned: 72400 },
          { hour: 'Dec', actual: 73650, planned: 73100 },
        ],
        categories: [
          { category: 'Pharma Cold-Storage', skus: 18, turnDays: 9.0, fillPct: 90, slaPct: 99.5, variance: 52100 },
          { category: 'Consumer Electronics', skus: 34, turnDays: 24.1, fillPct: 77, slaPct: 97.9, variance: 24800 },
          { category: 'Specialty Coffee', skus: 21, turnDays: 17.8, fillPct: 80, slaPct: 98.7, variance: 17900 },
          { category: 'Retail Apparel', skus: 45, turnDays: 40.2, fillPct: 70, slaPct: 95.9, variance: -11900 },
        ],
      },
    },
    healthScore: 89,
    kpis: {
      inbound: { value: 1240, unit: 'units', target: 1200, delta: '+3.3%', deltaNote: 'vs prior shift' },
      putaway: { value: 1085, unit: 'lines', target: 1120, delta: '96.9%', deltaNote: 'on-time SLA' },
      picking: { value: 2460, unit: 'units', target: 2400, delta: '+2.5%', deltaNote: 'vs plan (138 UPH)' },
      packed: { value: 2110, unit: 'cartons', target: 2250, delta: '5 cutoffs', deltaNote: 'remaining today' },
      utilization: { value: 84.2, unit: '%', target: 88, delta: '14.5%', deltaNote: 'pharma cold fill' },
      costToServe: { value: 'USD 3.85', unit: '/order', delta: '+1.2%', deltaNote: 'advisory partition' },
    },
    hourly: [
      { hour: '06:00', actual: 310, planned: 300, inbound: 148, outbound: 162 },
      { hour: '07:00', actual: 385, planned: 360, inbound: 192, outbound: 193 },
      { hour: '08:00', actual: 422, planned: 400, inbound: 210, outbound: 212 },
      { hour: '09:00', actual: 398, planned: 410, inbound: 195, outbound: 203 },
      { hour: '10:00', actual: 465, planned: 430, inbound: 235, outbound: 230 },
      { hour: '11:00', actual: 480, planned: 440, inbound: 260, outbound: 220 },
    ],
    exceptions: [
      { id: 'EX-O1', priority: 'Critical', type: 'Quality hold', target: 'PHR-INSULIN-GLARGINE · LOT-PHR-9942', meta: '12 packs placed on temperature excursion QA hold · C1-C01-R01-L1-B01', age: '24m', sla: 'Immediate', action: 'Inspect lot', route: 'inventory' },
      { id: 'EX-O2', priority: 'High', type: 'Damage variance', target: 'PHR-VACCINE-CARRIER-PCM-4L', meta: '4 units flagged damaged during morning cross-dock', age: '1h 08m', sla: 'Due in 1h', action: 'View stock', route: 'inventory' },
      { id: 'EX-O3', priority: 'Medium', type: 'Carrier dock wait', target: 'Parcel Trailer #US-4419 · DOOR-14', meta: 'Midwest hub pickup delayed 35m due to weather', age: '35m', sla: 'SLA watch', action: 'Open receiving', route: 'receiving' },
    ],
    pipeline: [
      { id: 'receiving', stage: 'Receiving', queue: '7 ASNs', wait: '21m avg', state: 'Normal', tone: 'success', detail: '4 cross-dock doors active with high-volume retail freight.' },
      { id: 'putaway', stage: 'Putaway', queue: '51 pallets', wait: '28m avg', state: 'Normal', tone: 'success', detail: 'High-bay reach trucks operating at 92% utilization.' },
      { id: 'picking', stage: 'Picking', queue: '96 lines', wait: '41m avg', state: 'Attention', tone: 'warning', detail: 'Surge in Midwest e-commerce priority orders.' },
      { id: 'packing', stage: 'Packing', queue: '48 cartons', wait: '19m avg', state: 'Normal', tone: 'success', detail: '6 benches staffed; auto-cartonizer online.' },
      { id: 'dispatch', stage: 'Dispatch', queue: '14 loads', wait: '35m avg', state: 'Bottleneck', tone: 'danger', detail: 'DOOR-14 carrier pickup delayed; staging buffer at 78%.' },
    ],
    receiving: {
      asnNumber: 'ASN-2026-ORD-4491',
      supplier: 'Midwest BioMed Cold Logistics Inc.',
      clientName: 'Apex Retail',
      dock: 'DOOR-14 (Pharma Intake)',
      status: 'In Progress',
      lines: [
        { id: 'RO-1', sku: 'PHR-INSULIN-GLARGINE-PEN-COLD', barcode: '8901234560036', desc: 'Pharmaceutical Cold-Storage Insulin Glargine Pen Pack', expected: 60, received: 48, damaged: 0, lot: 'LOT-PHR-9942', expiry: '2027-01-22', loc: 'C1-C01-R01-L1-B01', uom: 'PK' },
        { id: 'RO-2', sku: 'EVR-SMARTWATCH-OLED-S4', barcode: '8901234560098', desc: 'Consumer Electronics AMOLED Fitness Smartwatch Series 4', expected: 150, received: 150, damaged: 0, lot: 'LOT-SW-401', expiry: '—', loc: 'A1-A02-R05-L3-B08', uom: 'EA' },
      ],
    },
    categories: [
      { category: 'Pharma Cold-Storage', skus: 18, turnDays: 8.6, fillPct: 91, slaPct: 99.6, variance: 18400 },
      { category: 'Consumer Electronics', skus: 34, turnDays: 22.4, fillPct: 79, slaPct: 98.2, variance: 9200 },
      { category: 'Specialty Coffee', skus: 21, turnDays: 16.5, fillPct: 82, slaPct: 99.0, variance: 6150 },
      { category: 'Retail Apparel', skus: 45, turnDays: 38.0, fillPct: 72, slaPct: 96.4, variance: -4320 },
    ],
  },
};

export const CLIENTS = [
  { id: 'CLI-HSE', code: 'HSE-001', name: 'Himalayan Specialty Export & Cold-Storage Pvt. Ltd.', country: 'NP', tier: 'Enterprise' },
  { id: 'CLI-APX', code: 'APX-001', name: 'Apex Retail', country: 'US', tier: 'Gold' },
  { id: 'CLI-EVR', code: 'EVR-002', name: 'Everest Consumer Products', country: 'NP', tier: 'Gold' },
  { id: 'CLI-GDS', code: 'GDS-004', name: 'Global Distribution Services', country: 'US', tier: 'Standard' },
];

export const LOCATIONS = [
  { id: 'LOC-KTM-C1', short: 'C1-A01-R02-L1-B01', path: 'FAC-KTM1 › Cold Zone C1 › Aisle A01 › Rack R02 › Level L1 › Bin B01', facility: 'FAC-KTM1' },
  { id: 'LOC-KTM-A1', short: 'A1-A04-R01-L1-B02', path: 'FAC-KTM1 › Ambient A1 › Aisle A04 › Rack R01 › Level L1 › Bin B02', facility: 'FAC-KTM1' },
  { id: 'LOC-KTM-D1', short: 'RCV-D1-S01', path: 'FAC-KTM1 › Receiving Dock D1 › Staging Lane S01', facility: 'FAC-KTM1' },
  { id: 'LOC-ORD-C1', short: 'C1-C01-R01-L1-B01', path: 'FAC-ORD1 › Pharma Cold C1 › Aisle C01 › Rack R01 › Level L1 › Bin B01', facility: 'FAC-ORD1' },
  { id: 'LOC-ORD-A1', short: 'A1-A02-R05-L3-B08', path: 'FAC-ORD1 › High-Bay A1 › Aisle A02 › Rack R05 › Level L3 › Bin B08', facility: 'FAC-ORD1' },
];

export const NAV_GROUPS = [
  { id: 'overview', label: 'Overview', defaultOpen: true, items: [{ id: 'dashboard', label: 'Control Tower', route: 'dashboard', icon: 'dashboard' }] },
  { id: 'ops', label: 'Warehouse Operations', defaultOpen: true, items: [
    { id: 'receiving', label: 'Inbound & Receiving', route: 'receiving', icon: 'inbound' },
    { id: 'inventory', label: 'Inventory Balances', route: 'inventory', icon: 'boxes' },
    { id: 'putaway', label: 'Directed Putaway', route: 'preview:Directed Putaway', icon: 'move' },
  ]},
  { id: 'outbound', label: 'Outbound & Transport', defaultOpen: false, items: [
    { id: 'orders', label: 'Outbound Orders', route: 'preview:Outbound Orders', icon: 'send' },
    { id: 'tracking', label: 'Public Tracking', route: 'tracking', icon: 'truck' },
  ]},
  { id: 'analytics', label: 'Analytics & Finance', defaultOpen: true, items: [
    { id: 'analytics', label: 'Inventory & SLA Analytics', route: 'analytics', icon: 'chart' },
    { id: 'billing', label: 'Billing & Invoicing', route: 'preview:Billing & Invoicing', icon: 'receipt' },
  ]},
  { id: 'master', label: 'Master Data', defaultOpen: false, items: [
    { id: 'master', label: 'Country Master', route: 'master', icon: 'globe' },
    { id: 'carriers', label: 'Carriers & Zones', route: 'preview:Carriers & Zones', icon: 'truck' },
  ]},
  { id: 'system', label: 'Design System', defaultOpen: false, items: [
    { id: 'components', label: 'Component Showcase', route: 'components', icon: 'grid' },
    { id: 'login', label: 'Sign-In Screen', route: 'login', icon: 'lock' },
  ]},
];

const KTM_BASE = [
  { sku: 'APX-GELATO-VANILLA-1L-COLDCHAIN-RESERVE', name: 'Artisan Vanilla Bean Gelato 1L Cold-Chain Reserve Tub', barcode: '8901234560012', clientId: 'CLI-APX', loc: 'C1-A01-R02-L1-B01', lot: 'LOT-APX-GEL26', expiry: '2027-02-14', uom: 'EA', avail: 420, alloc: 85, quar: 0, dmg: 6, status: 'Expiring', currency: 'NPR', unitCost: 680, lastMove: '12m ago' },
  { sku: 'HSE-ILAM-ORTHODOX-TEA-250G', name: 'Himalayan Specialty Ilam First Flush Orthodox Tea 250g', barcode: '8901234560029', clientId: 'CLI-HSE', loc: 'A1-A04-R01-L1-B02', lot: 'LOT-HSE-2611A', expiry: '2028-04-30', uom: 'CS', avail: 1280, alloc: 240, quar: 0, dmg: 0, status: 'Available', currency: 'NPR', unitCost: 1450, lastMove: '28m ago' },
  { sku: 'EVR-ANC-HEADSET-PRO-X9', name: 'Everest Consumer Noise-Cancelling Wireless Headset Pro X9', barcode: '8901234560043', clientId: 'CLI-EVR', loc: 'A1-A04-R01-L1-B02', lot: 'LOT-EVR-H881', expiry: '—', uom: 'EA', avail: 64, alloc: 30, quar: 0, dmg: 3, status: 'Low Stock', currency: 'NPR', unitCost: 8900, lastMove: '1h ago' },
  { sku: 'APX-PREM-OLIVE-OIL-500ML', name: 'Extra Virgin Cold-Pressed Mediterranean Olive Oil 500ml', barcode: '8901234560067', clientId: 'CLI-APX', loc: 'RCV-D1-S01', lot: 'LOT-OLV-041', expiry: '2027-09-18', uom: 'EA', avail: 200, alloc: 50, quar: 0, dmg: 0, status: 'Available', currency: 'NPR', unitCost: 1120, lastMove: '18m ago' },
  { sku: 'HSE-CARDAMOM-GREEN-1KG', name: 'High-Altitude Nepali Green Cardamom Export Grade 1kg', barcode: '8901234560074', clientId: 'CLI-HSE', loc: 'A1-A04-R01-L1-B02', lot: 'LOT-CRD-2609', expiry: '2027-11-30', uom: 'BG', avail: 510, alloc: 90, quar: 15, dmg: 0, status: 'Available', currency: 'NPR', unitCost: 3200, lastMove: '41m ago' },
  { sku: 'HSE-PASHMINA-SHAWL-NATURAL', name: 'Handwoven Cashmere Pashmina Shawl Natural Ivory Gift Box', barcode: '8901234560128', clientId: 'CLI-HSE', loc: 'A1-A04-R01-L1-B02', lot: 'LOT-PSH-88', expiry: '—', uom: 'EA', avail: 38, alloc: 12, quar: 0, dmg: 0, status: 'Low Stock', currency: 'NPR', unitCost: 9500, lastMove: '1h ago' },
];

const ORD_BASE = [
  { sku: 'PHR-INSULIN-GLARGINE-PEN-COLD', name: 'Pharmaceutical Cold-Storage Insulin Glargine Pen Pack', barcode: '8901234560036', clientId: 'CLI-HSE', loc: 'C1-C01-R01-L1-B01', lot: 'LOT-PHR-9942', expiry: '2027-01-22', uom: 'PK', avail: 45, alloc: 18, quar: 12, dmg: 0, status: 'Quarantine', currency: 'USD', unitCost: 112.5, lastMove: '5m ago' },
  { sku: 'PHR-VACCINE-CARRIER-PCM-4L', name: 'Validated Phase-Change Medical Cold-Chain Carrier 4L', barcode: '8901234560081', clientId: 'CLI-HSE', loc: 'C1-C01-R01-L1-B01', lot: 'LOT-PCM-4410', expiry: '2028-12-31', uom: 'EA', avail: 112, alloc: 16, quar: 0, dmg: 4, status: 'Damaged', currency: 'USD', unitCost: 89.0, lastMove: '2h ago' },
  { sku: 'EVR-SMARTWATCH-OLED-S4', name: 'Consumer Electronics AMOLED Fitness Smartwatch Series 4', barcode: '8901234560098', clientId: 'CLI-EVR', loc: 'A1-A02-R05-L3-B08', lot: 'LOT-SW-401', expiry: '—', uom: 'EA', avail: 380, alloc: 120, quar: 0, dmg: 0, status: 'Available', currency: 'USD', unitCost: 149.99, lastMove: '14m ago' },
  { sku: 'APX-ESPRESSO-DARK-ROAST-1KG', name: 'Whole Bean Dark Roast Arabica Espresso Blend 1kg Bag', barcode: '8901234560111', clientId: 'CLI-APX', loc: 'A1-A02-R05-L3-B08', lot: 'LOT-ESP-109', expiry: '2027-06-15', uom: 'BG', avail: 740, alloc: 160, quar: 0, dmg: 0, status: 'Available', currency: 'USD', unitCost: 18.5, lastMove: '22m ago' },
  { sku: 'GDS-TRAIL-BOOT-GTX-42', name: 'All-Terrain Waterproof Hiking Boot Gore-Tex Size 42', barcode: '8901234560050', clientId: 'CLI-GDS', loc: 'A1-A02-R05-L3-B08', lot: 'LOT-GDS-FW26', expiry: '—', uom: 'PR', avail: 0, alloc: 0, quar: 0, dmg: 2, status: 'Out of Stock', currency: 'USD', unitCost: 118.0, lastMove: '3h ago' },
  { sku: 'GDS-COTTON-JACKET-NAVY-L', name: 'Heavyweight Organic Cotton Utility Field Jacket Navy L', barcode: '8901234560104', clientId: 'CLI-GDS', loc: 'A1-A02-R05-L3-B08', lot: 'LOT-APP-26Q4', expiry: '—', uom: 'EA', avail: 290, alloc: 40, quar: 0, dmg: 0, status: 'Available', currency: 'USD', unitCost: 74.0, lastMove: '55m ago' },
];

function expand(base, facilityId, countCycles = 4) {
  const out = [];
  for (let c = 0; c < countCycles; c++) {
    base.forEach((item, i) => {
      const id = `${facilityId}-${String(c * base.length + i + 1).padStart(3, '0')}`;
      out.push({
        id,
        facilityId,
        ...item,
        sku: c === 0 ? item.sku : `${item.sku}-L${c + 1}`,
        name: c === 0 ? item.name : `${item.name} (Lot ${c + 1})`,
        lot: c === 0 ? item.lot : `${item.lot}-${c + 1}`,
        avail: Math.max(0, item.avail + c * (i % 2 === 0 ? 35 : -10)),
        alloc: Math.max(0, item.alloc + c * 6),
      });
    });
  }
  return out;
}

export const INITIAL_INVENTORY = [
  ...expand(KTM_BASE, 'FAC-KTM1', 4), // 24 records for Kathmandu
  ...expand(ORD_BASE, 'FAC-ORD1', 4), // 24 records for Chicago
];

export const INITIAL_COUNTRIES = [
  { id: 'NP', iso2: 'NP', iso3: 'NPL', name: 'Nepal', currency: 'NPR', timezone: 'Asia/Kathmandu', calendar: 'BikramSambatDual', vatRate: '13% VAT', status: 'Active' },
  { id: 'US', iso2: 'US', iso3: 'USA', name: 'United States', currency: 'USD', timezone: 'America/Chicago', calendar: 'Gregorian', vatRate: 'State/Local', status: 'Active' },
  { id: 'AE', iso2: 'AE', iso3: 'ARE', name: 'United Arab Emirates', currency: 'AED', timezone: 'Asia/Dubai', calendar: 'Gregorian', vatRate: '5% VAT', status: 'Active' },
  { id: 'IN', iso2: 'IN', iso3: 'IND', name: 'India', currency: 'INR', timezone: 'Asia/Kolkata', calendar: 'Gregorian', vatRate: '18% GST', status: 'Active' },
  { id: 'GB', iso2: 'GB', iso3: 'GBR', name: 'United Kingdom', currency: 'GBP', timezone: 'Europe/London', calendar: 'Gregorian', vatRate: '20% VAT', status: 'Active' },
  { id: 'SG', iso2: 'SG', iso3: 'SGP', name: 'Singapore', currency: 'SGD', timezone: 'Asia/Singapore', calendar: 'Gregorian', vatRate: '9% GST', status: 'Active' },
  { id: 'JP', iso2: 'JP', iso3: 'JPN', name: 'Japan', currency: 'JPY', timezone: 'Asia/Tokyo', calendar: 'Gregorian', vatRate: '10%', status: 'Inactive' },
];

export const CURRENCIES = [
  { value: 'NPR', label: 'NPR — Nepalese Rupee', sublabel: '2 minor units' },
  { value: 'USD', label: 'USD — US Dollar', sublabel: '2 minor units' },
  { value: 'AED', label: 'AED — UAE Dirham', sublabel: '2 minor units' },
  { value: 'INR', label: 'INR — Indian Rupee', sublabel: '2 minor units' },
  { value: 'GBP', label: 'GBP — British Pound', sublabel: '2 minor units' },
  { value: 'SGD', label: 'SGD — Singapore Dollar', sublabel: '2 minor units' },
  { value: 'EUR', label: 'EUR — Euro', sublabel: '2 minor units' },
  { value: 'JPY', label: 'JPY — Japanese Yen', sublabel: '0 minor units' },
];

export const TIMEZONES = [
  { value: 'Asia/Kathmandu', label: 'Asia/Kathmandu (GMT+5:45)' },
  { value: 'America/Chicago', label: 'America/Chicago (CST/CDT)' },
  { value: 'Asia/Dubai', label: 'Asia/Dubai (GMT+4)' },
  { value: 'Asia/Kolkata', label: 'Asia/Kolkata (GMT+5:30)' },
  { value: 'Europe/London', label: 'Europe/London (GMT/BST)' },
  { value: 'Asia/Singapore', label: 'Asia/Singapore (GMT+8)' },
  { value: 'Asia/Tokyo', label: 'Asia/Tokyo (GMT+9)' },
];

export const DASHBOARD_STATES = [
  { id: 'live', label: 'Live Synthetic Snapshot' },
  { id: 'partial', label: 'Partial Evidence' },
  { id: 'unavailable', label: 'Projections Unavailable' },
  { id: 'stale', label: 'Stale Snapshot' },
  { id: 'zero', label: 'Verified Zero Activity' },
  { id: 'restricted', label: 'Restricted Financial' },
  { id: 'loading', label: 'Loading' },
  { id: 'error', label: 'Error & Retry' },
];
