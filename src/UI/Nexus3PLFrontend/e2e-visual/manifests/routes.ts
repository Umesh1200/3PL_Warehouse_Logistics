import { PersonaId } from './personas';

export interface RouteManifestEntry {
  id: string;
  name: string;
  route: string;
  module:
    | 'Public'
    | 'Control Tower'
    | 'Analytics'
    | 'Admin'
    | 'Global & Platform'
    | 'Warehouse Master'
    | 'Client & Partner Master'
    | 'Item & Catalog Master'
    | 'Operations Policies'
    | 'Inbound & Inventory'
    | 'Outbound & Dispatch'
    | 'Billing';
  expectedHeading: string;
  authRequired: boolean;
  authorizedPersonas: PersonaId[];
  isPilot?: boolean;
  hasEmptyState?: boolean;
  allow404?: boolean;
  notes?: string;
}

/**
 * Reconciled 64-route Visual QA manifest.
 * Matches App.tsx dedicated routes + 32 unique dynamic ADMIN_SCHEMA_ROUTES
 * (excluding /app/admin/facilities and /app/admin/clients duplicates, aliases, and wildcard fallback).
 */
export const ROUTE_MANIFEST: ReadonlyArray<RouteManifestEntry> = [
  // Public & Auth (3)
  { id: 'PUB-01', name: 'Landing Page', route: '/', module: 'Public', expectedHeading: 'Intelligent Warehouse Operations', authRequired: false, authorizedPersonas: ['public'] },
  { id: 'PUB-02', name: 'Operations Portal Sign In', route: '/login', module: 'Public', expectedHeading: 'Operations Portal Sign In', authRequired: false, authorizedPersonas: ['public'], isPilot: true },
  { id: 'PUB-03', name: 'Public Shipment Tracking', route: '/track/nonexistent-visual-qa-token', module: 'Public', expectedHeading: 'Public Shipment Tracking', authRequired: false, authorizedPersonas: ['public'], allow404: true, hasEmptyState: true },

  // Control Tower (1)
  { id: 'CT-01', name: 'Control Tower Dashboard', route: '/app/dashboard', module: 'Control Tower', expectedHeading: 'Operations Dashboard & Control Tower', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'], isPilot: true },

  // Analytics (7)
  { id: 'AN-01', name: 'Inventory Intelligence', route: '/app/analytics/inventory', module: 'Analytics', expectedHeading: 'Inventory Intelligence & Spatial Analytics', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'], isPilot: true, hasEmptyState: true },
  { id: 'AN-02', name: 'Space, Slotting & Affinity', route: '/app/analytics/slotting', module: 'Analytics', expectedHeading: 'Space Utilization, Slotting & Product Affinity', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'AN-03', name: 'Workforce Intelligence', route: '/app/analytics/workforce', module: 'Analytics', expectedHeading: 'Workforce & Labor Productivity Intelligence', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'AN-04', name: 'Transportation & Carrier Intelligence', route: '/app/analytics/transportation', module: 'Analytics', expectedHeading: 'Transportation & Carrier Intelligence', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'AN-05', name: 'Profitability & Cost-to-Serve', route: '/app/analytics/profitability', module: 'Analytics', expectedHeading: 'Profitability & Cost-to-Serve Analytics', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'AN-06', name: 'Operational Monitoring & Alerts', route: '/app/analytics/monitoring', module: 'Analytics', expectedHeading: 'Operational Monitoring & Alerts', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'], isPilot: true, hasEmptyState: true },
  { id: 'AN-07', name: 'Decision Intelligence Hub', route: '/app/analytics/decisions', module: 'Analytics', expectedHeading: 'Decision Intelligence & Advisory Action Hub', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'], isPilot: true },

  // Dedicated Admin (11)
  { id: 'ADM-01', name: 'Users & Security Identities', route: '/app/admin/users', module: 'Admin', expectedHeading: 'Users & Security Identities', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'ADM-02', name: 'Roles & Fine-Grained Permissions', route: '/app/admin/roles', module: 'Admin', expectedHeading: 'Roles & Fine-Grained Permissions', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'ADM-03', name: 'Client Tenants', route: '/app/admin/clients', module: 'Admin', expectedHeading: 'Client Tenants & Multi-Tenancy', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'ADM-04', name: 'Authorized Warehouse Facilities', route: '/app/admin/facilities', module: 'Admin', expectedHeading: 'Authorized Warehouse Facilities', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'ADM-05', name: 'Country Quarantine Diagnostics', route: '/app/admin/normalization-quarantine', module: 'Admin', expectedHeading: 'Country Normalization & Quarantine Diagnostics', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'ADM-06', name: 'Carriers, Zones & Rate Masters', route: '/app/admin/carriers', module: 'Admin', expectedHeading: 'Carriers, Zones & Rate Masters', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'ADM-07', name: 'Fleet, Driver & Dispatch Policies', route: '/app/admin/fleet', module: 'Admin', expectedHeading: 'Fleet, Driver & Dispatch Policies', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'ADM-08', name: 'Integration Hub & Credential Vault', route: '/app/admin/integrations', module: 'Admin', expectedHeading: 'Integration Hub & Credential Vault', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'ADM-09', name: 'Tax Jurisdictions', route: '/app/admin/tax-jurisdictions', module: 'Admin', expectedHeading: 'Tax Jurisdictions', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'ADM-10', name: 'Tax Rate Rules', route: '/app/admin/tax-rate-rules', module: 'Admin', expectedHeading: 'Tax Rate Rules', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'ADM-11', name: 'Client Tax Profiles', route: '/app/admin/client-tax-profiles', module: 'Admin', expectedHeading: 'Client Tax Profiles', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },

  // Dynamic MDM — Global & Platform (9)
  { id: 'MDM-01', name: 'Countries & Jurisdictions', route: '/app/admin/countries', module: 'Global & Platform', expectedHeading: 'Countries & Jurisdictions', authRequired: true, authorizedPersonas: ['superadmin'], isPilot: true },
  { id: 'MDM-02', name: 'ISO-4217 Currencies', route: '/app/admin/currencies', module: 'Global & Platform', expectedHeading: 'ISO-4217 Currencies', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'MDM-03', name: 'IANA Time Zones', route: '/app/admin/timezones', module: 'Global & Platform', expectedHeading: 'IANA Time Zones', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'MDM-04', name: 'Units of Measure', route: '/app/admin/uom', module: 'Global & Platform', expectedHeading: 'Units of Measure (UN/ECE)', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'MDM-05', name: 'Legal Entities', route: '/app/admin/legal-entities', module: 'Global & Platform', expectedHeading: 'Issuing Legal Entities', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'MDM-06', name: 'Compliance Policies', route: '/app/admin/compliance-policies', module: 'Global & Platform', expectedHeading: 'Country Compliance Policies', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'MDM-07', name: 'FX Rate Bulletins', route: '/app/admin/fx-rates', module: 'Global & Platform', expectedHeading: 'Foreign Exchange Rates', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'MDM-08', name: 'Holiday Calendars', route: '/app/admin/holiday-calendars', module: 'Global & Platform', expectedHeading: 'Holiday Calendars', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'MDM-09', name: 'Facility Calendars', route: '/app/admin/facility-calendars', module: 'Global & Platform', expectedHeading: 'Facility Operating Calendars', authRequired: true, authorizedPersonas: ['superadmin'] },

  // Dynamic MDM — Warehouse Master (6 unique beyond /facilities)
  { id: 'MDM-10', name: 'Warehouse Zones', route: '/app/admin/zones', module: 'Warehouse Master', expectedHeading: 'Warehouse Zones', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'MDM-11', name: 'Storage Locations', route: '/app/admin/locations', module: 'Warehouse Master', expectedHeading: 'Storage Locations & Hierarchy', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'MDM-12', name: 'Location Hierarchy Rules', route: '/app/admin/location-hierarchy-rules', module: 'Warehouse Master', expectedHeading: 'Location Hierarchy Rules', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'MDM-13', name: 'Dock Doors', route: '/app/admin/dock-doors', module: 'Warehouse Master', expectedHeading: 'Dock Doors', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'MDM-14', name: 'Warehouse Equipment', route: '/app/admin/equipment', module: 'Warehouse Master', expectedHeading: 'Warehouse Equipment (MHE)', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'MDM-15', name: 'Packaging Materials', route: '/app/admin/packaging-materials', module: 'Warehouse Master', expectedHeading: 'Packaging Materials & Cartons', authRequired: true, authorizedPersonas: ['superadmin'] },

  // Dynamic MDM — Client & Partner Master (5 unique beyond /clients)
  { id: 'MDM-16', name: 'Client Contacts', route: '/app/admin/client-contacts', module: 'Client & Partner Master', expectedHeading: 'Client Contacts', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'MDM-17', name: 'Client Facility Access Grants', route: '/app/admin/client-facility-access', module: 'Client & Partner Master', expectedHeading: 'Client Facility Access Grants', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'MDM-18', name: 'Client Operational Preferences', route: '/app/admin/client-preferences', module: 'Client & Partner Master', expectedHeading: 'Client Operational Preferences', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'MDM-19', name: 'Customers & Consignees', route: '/app/admin/customers', module: 'Client & Partner Master', expectedHeading: 'Customers & Consignees', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'MDM-20', name: 'Inbound Suppliers', route: '/app/admin/suppliers', module: 'Client & Partner Master', expectedHeading: 'Inbound Suppliers & Vendors', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },

  // Dynamic MDM — Item & Catalog Master (4)
  { id: 'MDM-21', name: 'Items & SKUs', route: '/app/admin/items', module: 'Item & Catalog Master', expectedHeading: 'Items & SKU Master', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'MDM-22', name: 'Product Categories', route: '/app/admin/item-categories', module: 'Item & Catalog Master', expectedHeading: 'Product Categories', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'MDM-23', name: 'Item Barcodes', route: '/app/admin/item-barcodes', module: 'Item & Catalog Master', expectedHeading: 'Item Barcodes & GTINs', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'MDM-24', name: 'Packaging Units', route: '/app/admin/packaging-units', module: 'Item & Catalog Master', expectedHeading: 'Item Packaging Hierarchy', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },

  // Dynamic MDM — Operations Policies (8)
  { id: 'MDM-25', name: 'Allocation Policies', route: '/app/admin/policies/allocation', module: 'Operations Policies', expectedHeading: 'Allocation Policies', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'MDM-26', name: 'Putaway Strategies', route: '/app/admin/policies/putaway', module: 'Operations Policies', expectedHeading: 'Putaway Strategy Rules', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'MDM-27', name: 'Picking Policies', route: '/app/admin/policies/picking', module: 'Operations Policies', expectedHeading: 'Picking Policies', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'MDM-28', name: 'Slotting Policies', route: '/app/admin/policies/slotting', module: 'Operations Policies', expectedHeading: 'Slotting Optimization Policies', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'MDM-29', name: 'Affinity Policies', route: '/app/admin/policies/affinity', module: 'Operations Policies', expectedHeading: 'Product Affinity Policies', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'MDM-30', name: 'Wave Policies', route: '/app/admin/policies/wave', module: 'Operations Policies', expectedHeading: 'Wave Planning Policies', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'MDM-31', name: 'Replenishment Policies', route: '/app/admin/policies/replenishment', module: 'Operations Policies', expectedHeading: 'Replenishment Policies', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },
  { id: 'MDM-32', name: 'Cycle-Count Policies', route: '/app/admin/policies/cycle-count', module: 'Operations Policies', expectedHeading: 'Cycle-Count Policies', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },

  // Inbound & Inventory (3)
  { id: 'OPS-01', name: 'Inbound Goods Receiving', route: '/app/inbound/receiving', module: 'Inbound & Inventory', expectedHeading: 'Inbound Goods Receiving', authRequired: true, authorizedPersonas: ['superadmin'], isPilot: true },
  { id: 'OPS-02', name: 'Directed Putaway & Relocation', route: '/app/inbound/putaway', module: 'Inbound & Inventory', expectedHeading: 'Directed Putaway & Relocation', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'OPS-03', name: 'Stock on Hand & Inventory Ledger', route: '/app/inventory/stock', module: 'Inbound & Inventory', expectedHeading: 'Stock on Hand & Inventory Ledger', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'], isPilot: true, hasEmptyState: true },

  // Outbound & Dispatch (6)
  { id: 'OPS-04', name: 'Outbound Orders & Allocation', route: '/app/outbound/orders', module: 'Outbound & Dispatch', expectedHeading: 'Outbound Orders & Allocation', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'], isPilot: true },
  { id: 'OPS-05', name: 'Pick Wave Planning & Release', route: '/app/outbound/waves', module: 'Outbound & Dispatch', expectedHeading: 'Pick Wave Planning & Release', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'OPS-06', name: 'Directed Picking & RF Execution', route: '/app/outbound/picking', module: 'Outbound & Dispatch', expectedHeading: 'Directed Picking & RF Execution', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'OPS-07', name: 'Packing & Cartonization', route: '/app/outbound/packing', module: 'Outbound & Dispatch', expectedHeading: 'Packing & Cartonization Workbench', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'OPS-08', name: 'Shipment Consolidation & BOL', route: '/app/outbound/shipping', module: 'Outbound & Dispatch', expectedHeading: 'Shipment Consolidation & BOL', authRequired: true, authorizedPersonas: ['superadmin'] },
  { id: 'OPS-09', name: 'Dispatch, Tracking & Courier Ops', route: '/app/transportation/dispatch', module: 'Outbound & Dispatch', expectedHeading: 'Dispatch, Tracking & Courier Operations', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'] },

  // Billing (1)
  { id: 'BIL-01', name: 'Billing, Tax & CBMS Workbench', route: '/app/billing', module: 'Billing', expectedHeading: 'Billing, Tax & CBMS Workbench', authRequired: true, authorizedPersonas: ['superadmin', 'clientadmin'], isPilot: true },
];

export const PILOT_ROUTES: ReadonlyArray<RouteManifestEntry> = ROUTE_MANIFEST.filter((r) => r.isPilot);
