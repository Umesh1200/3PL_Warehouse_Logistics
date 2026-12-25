import { UserType, normalizeUserTypeStrict } from '../../types/auth';
import { ADMIN_SCHEMA_ROUTES, AdminDomainModule } from '../../config/adminRoutes';
import { SchemaRegistryEntry } from '../../types/schema';
import { AppIconName, hasAppIcon } from '../common/AppIcon';

export interface NavItem {
  label: string;
  path: string;
  activePaths?: string[];
  permission?: string;
  permissions?: string[];
  allowedUserTypes?: UserType[];
  icon: AppIconName;
}

export interface NavSection {
  id: string;
  title: string;
  items: NavItem[];
  defaultOpen?: boolean;
}

export interface AuthNavChecker {
  user: { userType?: string | number | null } | null;
  isSuperAdmin: boolean;
  hasPermission: (p: string) => boolean;
  hasAnyPermission: (ps: string[]) => boolean;
}

const ADMIN_ROUTE_BY_PATH = new Map(ADMIN_SCHEMA_ROUTES.map((r) => [r.path, r]));

export function buildAdminDomainItems(
  moduleName: AdminDomainModule,
  registryEntries: SchemaRegistryEntry[] | null,
): NavItem[] {
  if (registryEntries) {
    const reconciled: NavItem[] = [];
    for (const e of registryEntries) {
      if (e.module !== moduleName || !e.route) continue;
      // P777-F02: NEVER trust remote route alone to broaden authorization.
      // Reconcile against authoritative ADMIN_SCHEMA_ROUTES; fail-closed on unknown routes.
      const authoritative = ADMIN_ROUTE_BY_PATH.get(e.route);
      if (!authoritative) continue;
      reconciled.push({
        label: e.pluralTitle || e.title || authoritative.label,
        path: authoritative.path,
        permissions: authoritative.requiredPermissions,
        allowedUserTypes: authoritative.allowedUserTypes,
        icon: hasAppIcon(e.icon) ? e.icon : authoritative.icon,
      });
    }
    return reconciled;
  }

  return ADMIN_SCHEMA_ROUTES.filter((r) => r.module === moduleName).map((r) => ({
    label: r.label,
    path: r.path,
    permissions: r.requiredPermissions,
    allowedUserTypes: r.allowedUserTypes,
    icon: r.icon,
  }));
}

/**
 * Single authoritative navigation registry for Nexus3PL (Phase 7.7.7).
 * Shared identically by Sidebar, Sidebar Search, Command Palette, and Breadcrumbs.
 * Preserves all existing route paths, active paths, permissions, and userType guards.
 */
export function buildNavigationSections(registryEntries: SchemaRegistryEntry[] | null): NavSection[] {
  return [
    {
      id: 'overview',
      title: 'Overview',
      defaultOpen: true,
      items: [
        {
          label: 'Control Tower',
          path: '/app/dashboard',
          permission: 'analytics:control-tower:view',
          icon: 'LayoutDashboard',
        },
      ],
    },
    {
      id: 'inbound',
      title: 'Inbound & receiving',
      defaultOpen: true,
      items: [
        {
          label: 'Inbound & Receiving',
          path: '/app/inbound',
          permissions: ['inbound:view', 'inbound:asn:view', 'inbound:receive'],
          icon: 'ArrowDownToLine',
        },
        {
          label: 'Directed Putaway',
          path: '/app/inbound/putaway',
          permissions: ['inbound:putaway', 'inbound:putaway:execute', 'inbound:putaway:manage', 'inbound:view'],
          icon: 'PackageCheck',
        },
      ],
    },
    {
      id: 'inventory',
      title: 'Inventory',
      defaultOpen: true,
      items: [
        {
          label: 'Inventory Balances',
          path: '/app/inventory',
          permission: 'inventory:view',
          icon: 'Boxes',
        },
      ],
    },
    {
      id: 'outbound',
      title: 'Outbound & fulfillment',
      defaultOpen: true,
      items: [
        {
          label: 'Outbound Orders',
          path: '/app/outbound/orders',
          activePaths: ['/app/outbound', '/app/outbound/orders'],
          permissions: ['outbound:orders:view', 'outbound:orders:create'],
          allowedUserTypes: [UserType.Staff, UserType.Client],
          icon: 'Send',
        },
        {
          label: 'Pick Waves',
          path: '/app/outbound/waves',
          permissions: ['outbound:waves:view', 'outbound:waves:manage'],
          allowedUserTypes: [UserType.Staff],
          icon: 'Layers',
        },
        {
          label: 'Directed Picking',
          path: '/app/outbound/picking',
          permissions: ['outbound:tasks:view', 'outbound:tasks:manage', 'outbound:pick'],
          allowedUserTypes: [UserType.Staff],
          icon: 'Barcode',
        },
        {
          label: 'Packing & Cartonization',
          path: '/app/outbound/packing',
          permissions: ['outbound:pack', 'outbound:ship'],
          allowedUserTypes: [UserType.Staff],
          icon: 'Package',
        },
        {
          label: 'Shipment Consolidation',
          path: '/app/outbound/shipping',
          permission: 'outbound:ship',
          allowedUserTypes: [UserType.Staff],
          icon: 'Navigation',
        },
      ],
    },
    {
      id: 'transportation',
      title: 'Transportation',
      defaultOpen: true,
      items: [
        {
          label: 'Transportation & Carriers',
          path: '/app/transportation',
          activePaths: ['/app/transportation', '/app/transportation/dispatch'],
          permissions: ['dispatch:view', 'dispatch:manage-runs', 'dispatch:execute-delivery', 'analytics:transportation:view'],
          icon: 'Truck',
        },
      ],
    },
    {
      id: 'analytics',
      title: 'Intelligence & analytics',
      defaultOpen: false,
      items: [
        {
          label: 'Inventory Intelligence',
          path: '/app/analytics/inventory',
          permission: 'analytics:inventory-health:view',
          allowedUserTypes: [UserType.Staff, UserType.Client],
          icon: 'BarChart3',
        },
        {
          label: 'Space, Slotting & Affinity',
          path: '/app/analytics/slotting',
          permissions: ['analytics:warehouse-heatmap:view', 'analytics:slotting:view'],
          allowedUserTypes: [UserType.Staff],
          icon: 'Layers',
        },
        {
          label: 'Workforce Intelligence',
          path: '/app/analytics/workforce',
          permissions: [
            'analytics:workforce:view',
            'analytics:workforce:self-view',
            'analytics:workforce:cost-view',
            'analytics:workforce:manage-standards',
          ],
          allowedUserTypes: [UserType.Staff],
          icon: 'Users',
        },
        {
          label: 'Transportation & Carrier Analytics',
          path: '/app/analytics/transportation',
          permissions: [
            'analytics:transportation:view',
            'analytics:transportation:claims:view',
            'analytics:transportation:financial:view',
          ],
          allowedUserTypes: [UserType.Staff, UserType.Client],
          icon: 'Truck',
        },
        {
          label: 'Profitability & Cost-to-Serve',
          path: '/app/analytics/profitability',
          permissions: ['analytics:profitability:view'],
          allowedUserTypes: [UserType.Staff],
          icon: 'TrendingUp',
        },
        {
          label: 'Monitoring & Alerts',
          path: '/app/analytics/monitoring',
          permissions: ['analytics:monitoring:view'],
          allowedUserTypes: [UserType.Staff, UserType.Client],
          icon: 'Activity',
        },
        {
          label: 'Decision Intelligence',
          path: '/app/analytics/decisions',
          permissions: ['analytics:decisions:labor:view', 'analytics:decisions:transportation:view'],
          allowedUserTypes: [UserType.Staff, UserType.Client],
          icon: 'Compass',
        },
      ],
    },
    {
      id: 'billing',
      title: 'Billing & finance',
      defaultOpen: false,
      items: [
        {
          label: 'Billing & Invoicing',
          path: '/app/billing',
          permissions: ['billing:view', 'billing:manage-rates', 'billing:generate-invoices'],
          allowedUserTypes: [UserType.Staff, UserType.Client],
          icon: 'Receipt',
        },
        {
          label: 'Tax Jurisdictions',
          path: '/app/admin/tax-jurisdictions',
          permissions: ['global:compliance:view', 'global:compliance:manage', 'billing:view', 'billing:manage-rates'],
          allowedUserTypes: [UserType.Staff],
          icon: 'ShieldCheck',
        },
        {
          label: 'Tax Rate Rules',
          path: '/app/admin/tax-rate-rules',
          permissions: ['global:compliance:view', 'global:compliance:manage', 'billing:view', 'billing:manage-rates'],
          allowedUserTypes: [UserType.Staff],
          icon: 'Sliders',
        },
        {
          label: 'Client Tax Profiles',
          path: '/app/admin/client-tax-profiles',
          permissions: ['clients:view', 'billing:view', 'billing:manage-rates', 'global:compliance:view'],
          allowedUserTypes: [UserType.Staff, UserType.Client],
          icon: 'CreditCard',
        },
      ],
    },
    {
      id: 'admin',
      title: 'Administration & security',
      defaultOpen: false,
      items: [
        {
          label: 'Users Directory',
          path: '/app/admin/users',
          permission: 'users:view',
          allowedUserTypes: [UserType.Staff, UserType.Client],
          icon: 'Users',
        },
        {
          label: 'Roles & Permissions',
          path: '/app/admin/roles',
          permission: 'roles:view',
          allowedUserTypes: [UserType.Staff],
          icon: 'ShieldCheck',
        },
        {
          label: 'Country Quarantine',
          path: '/app/admin/normalization-quarantine',
          permissions: ['global:normalization:view', 'facilities:manage'],
          allowedUserTypes: [UserType.Staff],
          icon: 'AlertTriangle',
        },
        {
          label: 'Carriers & Zones',
          path: '/app/admin/carriers',
          permissions: ['dispatch:view', 'billing:view', 'billing:manage-rates'],
          allowedUserTypes: [UserType.Staff],
          icon: 'Truck',
        },
        {
          label: 'Fleet & Dispatch Policies',
          path: '/app/admin/fleet',
          permissions: ['dispatch:view', 'dispatch:manage-runs', 'billing:view'],
          allowedUserTypes: [UserType.Staff],
          icon: 'ShieldCheck',
        },
        {
          label: 'Integration Hub & Vault',
          path: '/app/admin/integrations',
          permissions: ['integrations:view', 'integrations:manage', 'integrations:credentials:view', 'integrations:outbox:view'],
          allowedUserTypes: [UserType.Staff, UserType.Client],
          icon: 'Sliders',
        },
      ],
    },
    {
      id: 'global-master',
      title: 'Global & platform',
      defaultOpen: false,
      items: buildAdminDomainItems('Global & Platform', registryEntries),
    },
    {
      id: 'warehouse-master',
      title: 'Warehouse master',
      defaultOpen: false,
      items: buildAdminDomainItems('Warehouse Master', registryEntries),
    },
    {
      id: 'client-master',
      title: 'Client & partner master',
      defaultOpen: false,
      items: buildAdminDomainItems('Client & Partner Master', registryEntries),
    },
    {
      id: 'item-master',
      title: 'Item & catalog master',
      defaultOpen: false,
      items: buildAdminDomainItems('Item & Catalog Master', registryEntries),
    },
    {
      id: 'ops-policies',
      title: 'Operations policies',
      defaultOpen: false,
      items: buildAdminDomainItems('Operations Policies', registryEntries),
    },
  ];
}

export function isNavItemVisible(item: NavItem, auth: AuthNavChecker): boolean {
  if (item.allowedUserTypes && item.allowedUserTypes.length > 0) {
    const userType = auth.user ? normalizeUserTypeStrict(auth.user.userType) : null;
    if (!userType || !item.allowedUserTypes.includes(userType)) {
      return false;
    }
  }
  if (!item.permission && !item.permissions) return true;
  if (auth.isSuperAdmin) return true;
  if (item.permission && auth.hasPermission(item.permission)) return true;
  if (item.permissions && auth.hasAnyPermission(item.permissions)) return true;
  return false;
}

/**
 * P777-F04: Resolve the single most-specific matching navigation path.
 * Ensures /app/inbound/putaway activates ONLY Directed Putaway (not Inbound & Receiving too).
 */
export function findActiveNavPath(currentPath: string, items: NavItem[]): string | null {
  let exact: string | null = null;
  let bestPrefix: string | null = null;
  let bestPrefixLen = -1;

  for (const item of items) {
    if (currentPath === item.path || item.activePaths?.includes(currentPath)) {
      exact = item.path;
      break;
    }
    if (currentPath.startsWith(`${item.path}/`) && item.path.length > bestPrefixLen) {
      bestPrefix = item.path;
      bestPrefixLen = item.path.length;
    }
  }
  return exact ?? bestPrefix;
}

export function isRouteActive(currentPath: string, item: NavItem, activePathOverride?: string | null): boolean {
  if (activePathOverride !== undefined) {
    return activePathOverride === item.path;
  }
  return (
    currentPath === item.path ||
    currentPath.startsWith(`${item.path}/`) ||
    Boolean(item.activePaths?.includes(currentPath))
  );
}

export interface FlattenedNavItem extends NavItem {
  sectionId: string;
  sectionTitle: string;
}

export function flattenAuthorizedNavItems(
  sections: NavSection[],
  auth: AuthNavChecker,
): FlattenedNavItem[] {
  const out: FlattenedNavItem[] = [];
  for (const section of sections) {
    for (const item of section.items) {
      if (isNavItemVisible(item, auth)) {
        out.push({ ...item, sectionId: section.id, sectionTitle: section.title });
      }
    }
  }
  return out;
}
