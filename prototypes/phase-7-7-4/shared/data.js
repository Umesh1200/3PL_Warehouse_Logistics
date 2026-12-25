/**
 * Nexus3PL — Phase 7.7.4 Shared Deterministic Synthetic Fixtures
 * ZERO real customer data, ZERO credentials, ZERO external network calls.
 */

export const WAREHOUSES = [
  {
    id: 'FAC-KTM1',
    code: 'FAC-KTM1',
    name: 'Kathmandu Fulfillment',
    country: 'Nepal',
    countryCode: 'NP',
    timezone: 'Asia/Kathmandu',
    currency: 'NPR',
    calendar: 'Bikram Sambat Dual (2083-09-05 BS)',
    localDate: '2026-12-20',
    localTime: '19:45 NPT',
  },
  {
    id: 'FAC-ORD1',
    code: 'FAC-ORD1',
    name: 'Chicago Central Hub',
    country: 'United States',
    countryCode: 'US',
    timezone: 'America/Chicago',
    currency: 'USD',
    calendar: 'Gregorian',
    localDate: '2026-12-20',
    localTime: '08:00 CST',
  },
  {
    id: 'FAC-DXB1',
    code: 'FAC-DXB1',
    name: 'Dubai Jebel Ali Regional DC',
    country: 'United Arab Emirates',
    countryCode: 'AE',
    timezone: 'Asia/Dubai',
    currency: 'AED',
    calendar: 'Gregorian',
    localDate: '2026-12-20',
    localTime: '18:00 GST',
  },
];

export const CLIENTS = [
  { id: 'CLI-HSE', code: 'HSE-001', name: 'Himalayan Specialty Export & Cold-Storage Pvt. Ltd.', country: 'NP', tier: 'Enterprise' },
  { id: 'CLI-APX', code: 'APX-001', name: 'Apex Retail', country: 'US', tier: 'Gold' },
  { id: 'CLI-EVR', code: 'EVR-002', name: 'Everest Consumer Products', country: 'NP', tier: 'Gold' },
  { id: 'CLI-GDS', code: 'GDS-004', name: 'Global Distribution Services', country: 'AE', tier: 'Standard' },
];

export const LOCATION_HIERARCHY = [
  { id: 'LOC-KTM-C1', path: 'FAC-KTM1 › Cold Zone C1 › Aisle A01 › Rack R02 › Level L1 › Bin B01', short: 'C1-A01-R02-L1-B01', facility: 'FAC-KTM1', zone: 'Cold Zone C1' },
  { id: 'LOC-KTM-C2', path: 'FAC-KTM1 › Cold Zone C1 › Aisle A01 › Rack R03 › Level L2 › Bin B04', short: 'C1-A01-R03-L2-B04', facility: 'FAC-KTM1', zone: 'Cold Zone C1' },
  { id: 'LOC-KTM-A1', path: 'FAC-KTM1 › Ambient A1 › Aisle A04 › Rack R01 › Level L1 › Bin B02', short: 'A1-A04-R01-L1-B02', facility: 'FAC-KTM1', zone: 'Ambient A1' },
  { id: 'LOC-KTM-Q1', path: 'FAC-KTM1 › Quarantine Q1 › Aisle Q01 › Rack R01 › Level L1 › Bin HOLD', short: 'Q1-Q01-R01-HOLD', facility: 'FAC-KTM1', zone: 'Quarantine Q1' },
  { id: 'LOC-KTM-D1', path: 'FAC-KTM1 › Receiving Dock D1 › Staging Lane S01', short: 'RCV-D1-S01', facility: 'FAC-KTM1', zone: 'Receiving Dock' },
  { id: 'LOC-ORD-A1', path: 'FAC-ORD1 › High-Bay A1 › Aisle A02 › Rack R05 › Level L3 › Bin B08', short: 'A1-A02-R05-L3-B08', facility: 'FAC-ORD1', zone: 'High-Bay A1' },
  { id: 'LOC-ORD-C1', path: 'FAC-ORD1 › Pharma Cold C1 › Aisle C01 › Rack R01 › Level L1 › Bin B01', short: 'C1-C01-R01-L1-B01', facility: 'FAC-ORD1', zone: 'Pharma Cold C1' },
  { id: 'LOC-DXB-A2', path: 'FAC-DXB1 › Bulk Storage A2 › Aisle B03 › Rack R04 › Level L2 › Bin B06', short: 'A2-B03-R04-L2-B06', facility: 'FAC-DXB1', zone: 'Bulk Storage A2' },
];

export const NAV_GROUPS = [
  {
    id: 'overview',
    label: 'Overview',
    defaultOpen: true,
    items: [
      { id: 'dashboard', label: 'Control Tower', route: 'dashboard', icon: 'dashboard' },
    ],
  },
  {
    id: 'operations',
    label: 'Warehouse Operations',
    defaultOpen: true,
    items: [
      { id: 'receiving', label: 'Inbound & Receiving', route: 'receiving', icon: 'inbound', badge: '2' },
      { id: 'inventory', label: 'Inventory Balances', route: 'inventory', icon: 'boxes' },
      { id: 'putaway', label: 'Directed Putaway', route: 'preview:Directed Putaway', icon: 'move' },
    ],
  },
  {
    id: 'outbound',
    label: 'Outbound & Transport',
    defaultOpen: false,
    items: [
      { id: 'orders', label: 'Outbound Orders', route: 'preview:Outbound Orders', icon: 'send' },
      { id: 'waves', label: 'Pick Waves', route: 'preview:Pick Waves', icon: 'layers' },
      { id: 'tracking', label: 'Public Tracking', route: 'tracking', icon: 'truck' },
    ],
  },
  {
    id: 'analytics',
    label: 'Analytics & Finance',
    defaultOpen: true,
    items: [
      { id: 'analytics', label: 'Inventory & SLA Analytics', route: 'analytics', icon: 'chart' },
      { id: 'billing', label: 'Billing & Invoicing', route: 'preview:Billing & Invoicing', icon: 'receipt' },
    ],
  },
  {
    id: 'master',
    label: 'Master Data',
    defaultOpen: false,
    items: [
      { id: 'master', label: 'Country & Item Master', route: 'master', icon: 'globe' },
      { id: 'locations', label: 'Storage Locations', route: 'preview:Storage Locations', icon: 'pin' },
      { id: 'carriers', label: 'Carriers & Zones', route: 'preview:Carriers & Zones', icon: 'truck' },
    ],
  },
  {
    id: 'system',
    label: 'Design System',
    defaultOpen: false,
    items: [
      { id: 'components', label: 'Component Showcase', route: 'components', icon: 'grid' },
      { id: 'login', label: 'Sign-In Screen', route: 'login', icon: 'lock' },
    ],
  },
];

const BASE_INVENTORY = [
  { sku: 'APX-GELATO-VANILLA-1L-COLDCHAIN-RESERVE', name: 'Artisan Vanilla Bean Gelato 1L Cold-Chain Reserve Tub', barcode: '8901234560012', clientId: 'CLI-APX', facility: 'FAC-KTM1', loc: 'C1-A01-R02-L1-B01', lot: 'LOT-APX-GEL26', expiry: '2027-02-14', uom: 'EA', avail: 420, alloc: 85, quar: 0, dmg: 6, status: 'Expiring', currency: 'NPR', unitCost: 680, lastMove: '12m ago' },
  { sku: 'HSE-ILAM-ORTHODOX-TEA-250G', name: 'Himalayan Specialty Ilam First Flush Orthodox Tea 250g', barcode: '8901234560029', clientId: 'CLI-HSE', facility: 'FAC-KTM1', loc: 'A1-A04-R01-L1-B02', lot: 'LOT-HSE-2611A', expiry: '2028-04-30', uom: 'CS', avail: 1280, alloc: 240, quar: 0, dmg: 0, status: 'Available', currency: 'NPR', unitCost: 1450, lastMove: '28m ago' },
  { sku: 'PHR-INSULIN-GLARGINE-PEN-COLD', name: 'Pharmaceutical Cold-Storage Insulin Glargine Pen Pack', barcode: '8901234560036', clientId: 'CLI-HSE', facility: 'FAC-ORD1', loc: 'C1-C01-R01-L1-B01', lot: 'LOT-PHR-9942', expiry: '2027-01-22', uom: 'PK', avail: 45, alloc: 18, quar: 12, dmg: 0, status: 'Quarantine', currency: 'USD', unitCost: 112.5, lastMove: '5m ago' },
  { sku: 'EVR-ANC-HEADSET-PRO-X9', name: 'Everest Consumer Noise-Cancelling Wireless Headset Pro X9', barcode: '8901234560043', clientId: 'CLI-EVR', facility: 'FAC-KTM1', loc: 'A1-A04-R01-L1-B02', lot: 'LOT-EVR-H881', expiry: '—', uom: 'EA', avail: 64, alloc: 30, quar: 0, dmg: 3, status: 'Low Stock', currency: 'NPR', unitCost: 8900, lastMove: '1h ago' },
  { sku: 'GDS-TRAIL-BOOT-GTX-42', name: 'All-Terrain Waterproof Hiking Boot Gore-Tex Size 42', barcode: '8901234560050', clientId: 'CLI-GDS', facility: 'FAC-DXB1', loc: 'A2-B03-R04-L2-B06', lot: 'LOT-GDS-FW26', expiry: '—', uom: 'PR', avail: 0, alloc: 0, quar: 0, dmg: 2, status: 'Out of Stock', currency: 'AED', unitCost: 245, lastMove: '3h ago' },
  { sku: 'APX-PREM-OLIVE-OIL-500ML', name: 'Extra Virgin Cold-Pressed Mediterranean Olive Oil 500ml', barcode: '8901234560067', clientId: 'CLI-APX', facility: 'FAC-KTM1', loc: 'RCV-D1-S01', lot: 'LOT-OLV-041', expiry: '2027-09-18', uom: 'EA', avail: 200, alloc: 50, quar: 0, dmg: 0, status: 'Available', currency: 'NPR', unitCost: 1120, lastMove: '18m ago' },
  { sku: 'HSE-CARDAMOM-GREEN-1KG', name: 'High-Altitude Nepali Green Cardamom Export Grade 1kg', barcode: '8901234560074', clientId: 'CLI-HSE', facility: 'FAC-KTM1', loc: 'A1-A04-R01-L1-B02', lot: 'LOT-CRD-2609', expiry: '2027-11-30', uom: 'BG', avail: 510, alloc: 90, quar: 15, dmg: 0, status: 'Available', currency: 'NPR', unitCost: 3200, lastMove: '41m ago' },
  { sku: 'PHR-VACCINE-CARRIER-PCM-4L', name: 'Validated Phase-Change Medical Cold-Chain Carrier 4L', barcode: '8901234560081', clientId: 'CLI-HSE', facility: 'FAC-ORD1', loc: 'C1-C01-R01-L1-B01', lot: 'LOT-PCM-4410', expiry: '2028-12-31', uom: 'EA', avail: 112, alloc: 16, quar: 0, dmg: 4, status: 'Damaged', currency: 'USD', unitCost: 89.0, lastMove: '2h ago' },
  { sku: 'EVR-SMARTWATCH-OLED-S4', name: 'Consumer Electronics AMOLED Fitness Smartwatch Series 4', barcode: '8901234560098', clientId: 'CLI-EVR', facility: 'FAC-ORD1', loc: 'A1-A02-R05-L3-B08', lot: 'LOT-SW-401', expiry: '—', uom: 'EA', avail: 380, alloc: 120, quar: 0, dmg: 0, status: 'Available', currency: 'USD', unitCost: 149.99, lastMove: '14m ago' },
  { sku: 'GDS-COTTON-JACKET-NAVY-L', name: 'Heavyweight Organic Cotton Utility Field Jacket Navy L', barcode: '8901234560104', clientId: 'CLI-GDS', facility: 'FAC-DXB1', loc: 'A2-B03-R04-L2-B06', lot: 'LOT-APP-26Q4', expiry: '—', uom: 'EA', avail: 290, alloc: 40, quar: 0, dmg: 0, status: 'Available', currency: 'AED', unitCost: 168, lastMove: '55m ago' },
  { sku: 'APX-ESPRESSO-DARK-ROAST-1KG', name: 'Whole Bean Dark Roast Arabica Espresso Blend 1kg Bag', barcode: '8901234560111', clientId: 'CLI-APX', facility: 'FAC-ORD1', loc: 'A1-A02-R05-L3-B08', lot: 'LOT-ESP-109', expiry: '2027-06-15', uom: 'BG', avail: 740, alloc: 160, quar: 0, dmg: 0, status: 'Available', currency: 'USD', unitCost: 18.5, lastMove: '22m ago' },
  { sku: 'HSE-PASHMINA-SHAWL-NATURAL', name: 'Handwoven Cashmere Pashmina Shawl Natural Ivory Gift Box', barcode: '8901234560128', clientId: 'CLI-HSE', facility: 'FAC-KTM1', loc: 'A1-A04-R01-L1-B02', lot: 'LOT-PSH-88', expiry: '—', uom: 'EA', avail: 38, alloc: 12, quar: 0, dmg: 0, status: 'Low Stock', currency: 'NPR', unitCost: 9500, lastMove: '1h ago' },
];

// Expand deterministically to 36 records (3 full pages at 10/page, 4 at 10, etc.)
export const INITIAL_INVENTORY = [];
for (let cycle = 0; cycle < 3; cycle++) {
  BASE_INVENTORY.forEach((item, i) => {
    const suffix = cycle === 0 ? '' : `-B${cycle + 1}`;
    const idx = cycle * BASE_INVENTORY.length + i + 1;
    INITIAL_INVENTORY.push({
      id: `INV-${String(idx).padStart(3, '0')}`,
      ...item,
      sku: `${item.sku}${suffix}`,
      name: cycle === 0 ? item.name : `${item.name} (Reserve Batch ${cycle + 1})`,
      lot: `${item.lot}${cycle === 0 ? '' : `-${cycle + 1}`}`,
      avail: Math.max(0, item.avail + (cycle * (i % 3 === 0 ? 40 : -15))),
      alloc: Math.max(0, item.alloc + (cycle * 5)),
      quar: cycle === 1 && i === 4 ? 8 : item.quar,
      dmg: item.dmg,
    });
  });
}

export const INITIAL_COUNTRIES = [
  { id: 'NP', iso2: 'NP', iso3: 'NPL', name: 'Nepal', currency: 'NPR', timezone: 'Asia/Kathmandu', calendar: 'BikramSambatDual', vatRate: '13%', status: 'Active', fiscalStart: 'Shrawan (Jul)' },
  { id: 'US', iso2: 'US', iso3: 'USA', name: 'United States', currency: 'USD', timezone: 'America/Chicago', calendar: 'Gregorian', vatRate: 'State/Local', status: 'Active', fiscalStart: 'January' },
  { id: 'AE', iso2: 'AE', iso3: 'ARE', name: 'United Arab Emirates', currency: 'AED', timezone: 'Asia/Dubai', calendar: 'Gregorian', vatRate: '5%', status: 'Active', fiscalStart: 'January' },
  { id: 'IN', iso2: 'IN', iso3: 'IND', name: 'India', currency: 'INR', timezone: 'Asia/Kolkata', calendar: 'Gregorian', vatRate: '18% GST', status: 'Active', fiscalStart: 'April' },
  { id: 'GB', iso2: 'GB', iso3: 'GBR', name: 'United Kingdom', currency: 'GBP', timezone: 'Europe/London', calendar: 'Gregorian', vatRate: '20% VAT', status: 'Active', fiscalStart: 'April' },
  { id: 'SG', iso2: 'SG', iso3: 'SGP', name: 'Singapore', currency: 'SGD', timezone: 'Asia/Singapore', calendar: 'Gregorian', vatRate: '9% GST', status: 'Active', fiscalStart: 'January' },
  { id: 'DE', iso2: 'DE', iso3: 'DEU', name: 'Germany', currency: 'EUR', timezone: 'Europe/Berlin', calendar: 'Gregorian', vatRate: '19% MwSt', status: 'Active', fiscalStart: 'January' },
  { id: 'JP', iso2: 'JP', iso3: 'JPN', name: 'Japan', currency: 'JPY', timezone: 'Asia/Tokyo', calendar: 'Gregorian', vatRate: '10%', status: 'Inactive', fiscalStart: 'April' },
];

export const INITIAL_RECEIVING = {
  asnNumber: 'ASN-2026-1220-014',
  clientName: 'Himalayan Specialty Export & Cold-Storage Pvt. Ltd.',
  supplier: 'Ilam Highland Tea & Dairy Cooperative',
  facility: 'FAC-KTM1',
  dock: 'DOOR-02 (Cold-Chain Intake)',
  status: 'In Progress',
  lines: [
    {
      id: 'RL-1',
      sku: 'APX-GELATO-VANILLA-1L-COLDCHAIN-RESERVE',
      barcode: '8901234560012',
      description: 'Artisan Vanilla Bean Gelato 1L Cold-Chain Reserve Tub',
      expected: 120,
      received: 96,
      damaged: 2,
      lot: 'LOT-APX-GEL26-R',
      expiry: '2027-06-30',
      location: 'C1-A01-R02-L1-B01',
      uom: 'EA',
    },
    {
      id: 'RL-2',
      sku: 'HSE-ILAM-ORTHODOX-TEA-250G',
      barcode: '8901234560029',
      description: 'Himalayan Specialty Ilam First Flush Orthodox Tea 250g',
      expected: 200,
      received: 200,
      damaged: 0,
      lot: 'LOT-HSE-2612B',
      expiry: '2028-08-31',
      location: 'A1-A04-R01-L1-B02',
      uom: 'CS',
    },
    {
      id: 'RL-3',
      sku: 'APX-PREM-OLIVE-OIL-500ML',
      barcode: '8901234560067',
      description: 'Extra Virgin Cold-Pressed Mediterranean Olive Oil 500ml',
      expected: 80,
      received: 0,
      damaged: 0,
      lot: 'LOT-OLV-042',
      expiry: '2027-12-15',
      location: 'RCV-D1-S01',
      uom: 'EA',
    },
  ],
};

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

export const HOURLY_THROUGHPUT = [
  { hour: '06:00', inbound: 42, picking: 68, packed: 54 },
  { hour: '08:00', inbound: 76, picking: 124, packed: 110 },
  { hour: '10:00', inbound: 95, picking: 162, packed: 148 },
  { hour: '12:00', inbound: 64, picking: 138, packed: 129 },
  { hour: '14:00', inbound: 88, picking: 174, packed: 159 },
  { hour: '16:00', inbound: 72, picking: 152, packed: 144 },
  { hour: '18:00', inbound: 49, picking: 96, packed: 91 },
];

export const ANALYTICS_CATEGORIES = [
  { category: 'Cold-Chain Dairy', skuCount: 14, turnDays: 11.2, fillPct: 86, slaPct: 98.4, varianceNPR: 42500 },
  { category: 'Specialty Tea & Dry', skuCount: 28, turnDays: 24.5, fillPct: 74, slaPct: 99.1, varianceNPR: 18200 },
  { category: 'Pharma Cold-Storage', skuCount: 9, turnDays: 8.6, fillPct: 91, slaPct: 99.6, varianceNPR: 61400 },
  { category: 'Consumer Electronics', skuCount: 19, turnDays: 31.0, fillPct: 68, slaPct: 96.2, varianceNPR: -14800 },
  { category: 'Apparel & Footwear', skuCount: 22, turnDays: 42.4, fillPct: 59, slaPct: 94.8, varianceNPR: -22100 },
];

export const TRACKING_SAMPLES = {
  'NX-2026-KTM-8841': {
    ref: 'NX-2026-KTM-8841',
    status: 'In Transit',
    carrier: 'Nexus Express Regional',
    origin: 'Kathmandu Fulfillment (NP)',
    destination: 'Pokhara Medical Distribution Center (NP)',
    eta: 'Dec 21, 2026 · 14:30 NPT (2083-09-06 BS)',
    packages: '4 cartons · 18.4 kg',
    events: [
      { time: 'Dec 20, 17:15 NPT', location: 'Mugling Transit Hub', note: 'Departed regional sortation facility', done: true },
      { time: 'Dec 20, 11:40 NPT', location: 'Kathmandu Fulfillment', note: 'Manifested and handed to carrier', done: true },
      { time: 'Dec 20, 09:05 NPT', location: 'Kathmandu Fulfillment', note: 'Packed, sealed and cold-chain verified', done: true },
      { time: 'Expected Dec 21', location: 'Pokhara Destination', note: 'Scheduled final delivery & POD signature', done: false },
    ],
  },
};

export const NOTIFICATIONS = [
  { id: 'N1', level: 'warning', title: 'Expiring lot approaching 60-day threshold', meta: 'APX-GELATO-VANILLA-1L · 12m ago' },
  { id: 'N2', level: 'danger', title: 'Quarantine hold placed on insulin batch', meta: 'LOT-PHR-9942 · FAC-ORD1 · 24m ago' },
  { id: 'N3', level: 'info', title: 'ASN-2026-1220-014 awaiting dock closeout', meta: 'DOOR-02 · 1 line remaining · 42m ago' },
];
