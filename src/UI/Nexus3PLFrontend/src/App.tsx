import React, { useEffect } from 'react';
import { RouterProvider, useRouter } from './context/RouterContext';
import { AuthProvider } from './context/AuthContext';
import { FacilityProvider } from './context/FacilityContext';
import { LandingPage } from './pages/LandingPage';
import { LoginPage } from './pages/auth/LoginPage';
import { AppShell } from './components/layout/AppShell';
import { ProtectedRoute } from './components/auth/ProtectedRoute';
import { DashboardPage } from './pages/DashboardPage';
import { ADMIN_SCHEMA_ROUTE_MAP } from './config/adminRoutes';
import { UserType } from './types/auth';
import { NexusToaster } from './components/ui/Toast';
import './styles/base.css';

// Route-level code splitting (Phase 7.7.15) — keeps initial bundle lean and eliminates >500 kB chunk warnings
const UsersPage = React.lazy(() =>
  import('./pages/admin/UsersPage').then((m) => ({ default: m.UsersPage })),
);
const RolesPage = React.lazy(() =>
  import('./pages/admin/RolesPage').then((m) => ({ default: m.RolesPage })),
);
const ClientsPage = React.lazy(() =>
  import('./pages/admin/ClientsPage').then((m) => ({ default: m.ClientsPage })),
);
const FacilitiesPage = React.lazy(() =>
  import('./pages/admin/FacilitiesPage').then((m) => ({ default: m.FacilitiesPage })),
);
const NormalizationQuarantinePage = React.lazy(() =>
  import('./pages/admin/NormalizationQuarantinePage').then((m) => ({
    default: m.NormalizationQuarantinePage,
  })),
);
const MetadataAdminPage = React.lazy(() =>
  import('./pages/admin/MetadataAdminPage').then((m) => ({ default: m.MetadataAdminPage })),
);
const ReceivingPage = React.lazy(() =>
  import('./pages/inbound/ReceivingPage').then((m) => ({ default: m.ReceivingPage })),
);
const PutawayPage = React.lazy(() =>
  import('./pages/inbound/PutawayPage').then((m) => ({ default: m.PutawayPage })),
);
const StockOnHandPage = React.lazy(() =>
  import('./pages/inventory/StockOnHandPage').then((m) => ({ default: m.StockOnHandPage })),
);
const OutboundOrdersPage = React.lazy(() =>
  import('./pages/outbound/OutboundOrdersPage').then((m) => ({ default: m.OutboundOrdersPage })),
);
const PickWavesPage = React.lazy(() =>
  import('./pages/outbound/PickWavesPage').then((m) => ({ default: m.PickWavesPage })),
);
const PickingWorkstationPage = React.lazy(() =>
  import('./pages/outbound/PickingWorkstationPage').then((m) => ({
    default: m.PickingWorkstationPage,
  })),
);
const PackingWorkstationPage = React.lazy(() =>
  import('./pages/outbound/PackingWorkstationPage').then((m) => ({
    default: m.PackingWorkstationPage,
  })),
);
const ShipmentConsolidationPage = React.lazy(() =>
  import('./pages/outbound/ShipmentConsolidationPage').then((m) => ({
    default: m.ShipmentConsolidationPage,
  })),
);
const DispatchAndCourierPage = React.lazy(() =>
  import('./pages/transportation/DispatchAndCourierPage').then((m) => ({
    default: m.DispatchAndCourierPage,
  })),
);
const BillingWorkbenchPage = React.lazy(() =>
  import('./pages/billing/BillingWorkbenchPage').then((m) => ({
    default: m.BillingWorkbenchPage,
  })),
);
const TaxMasterAdminPage = React.lazy(() =>
  import('./pages/admin/TaxMasterAdminPage').then((m) => ({ default: m.TaxMasterAdminPage })),
);
const CarrierMasterAdminPage = React.lazy(() =>
  import('./pages/admin/CarrierMasterAdminPage').then((m) => ({
    default: m.CarrierMasterAdminPage,
  })),
);
const FleetAndDispatchPolicyAdminPage = React.lazy(() =>
  import('./pages/admin/FleetAndDispatchPolicyAdminPage').then((m) => ({
    default: m.FleetAndDispatchPolicyAdminPage,
  })),
);
const IntegrationHubAdminPage = React.lazy(() =>
  import('./pages/admin/IntegrationHubAdminPage').then((m) => ({
    default: m.IntegrationHubAdminPage,
  })),
);
const PublicTrackingPage = React.lazy(() =>
  import('./pages/transportation/PublicTrackingPage').then((m) => ({
    default: m.PublicTrackingPage,
  })),
);
const InventoryIntelligencePage = React.lazy(() =>
  import('./pages/analytics/InventoryIntelligencePage').then((m) => ({
    default: m.InventoryIntelligencePage,
  })),
);
const SlottingIntelligencePage = React.lazy(() =>
  import('./pages/analytics/SlottingIntelligencePage').then((m) => ({
    default: m.SlottingIntelligencePage,
  })),
);
const WorkforceIntelligencePage = React.lazy(() =>
  import('./pages/analytics/WorkforceIntelligencePage').then((m) => ({
    default: m.WorkforceIntelligencePage,
  })),
);
const TransportationIntelligencePage = React.lazy(() =>
  import('./pages/analytics/Transportation/TransportationIntelligencePage').then((m) => ({
    default: m.TransportationIntelligencePage,
  })),
);
const ProfitabilityIntelligencePage = React.lazy(() =>
  import('./pages/analytics/Profitability/ProfitabilityIntelligencePage').then((m) => ({
    default: m.ProfitabilityIntelligencePage,
  })),
);
const MonitoringAlertsPage = React.lazy(() =>
  import('./pages/analytics/Monitoring/MonitoringAlertsPage').then((m) => ({
    default: m.MonitoringAlertsPage,
  })),
);
const DecisionIntelligencePage = React.lazy(() =>
  import('./pages/analytics/Decisions/DecisionIntelligencePage').then((m) => ({
    default: m.DecisionIntelligencePage,
  })),
);

const RouteLoadingFallback: React.FC<{ label?: string }> = ({ label = 'Loading workspace…' }) => (
  <div
    className="n3-route-loading"
    role="status"
    aria-live="polite"
    data-testid="route-loading-fallback"
  >
    {label}
  </div>
);

const DevDesignSystemReviewPage = import.meta.env.DEV
  ? React.lazy(() =>
      import('./pages/dev/DesignSystemReviewPage').then((m) => ({
        default: m.DesignSystemReviewPage,
      }))
    )
  : null;

const AppRoutes: React.FC = () => {
  const { path } = useRouter();

  // Sync document title for non-AppShell routes (WCAG 2.4.2 Page Titled)
  useEffect(() => {
    if (path.startsWith('/app')) return;
    if (import.meta.env.DEV && path === '/__dev/design-system') {
      document.title = 'Design System Review — Nexus3PL';
    } else if (path === '/login') {
      document.title = 'Sign In — Nexus3PL';
    } else if (path.startsWith('/track/')) {
      document.title = 'Public Shipment Tracking — Nexus3PL';
    } else {
      document.title = 'Nexus3PL — Enterprise 3PL Warehouse & Logistics';
    }
  }, [path]);

  if (import.meta.env.DEV && DevDesignSystemReviewPage && path === '/__dev/design-system') {
    return (
      <React.Suspense fallback={<RouteLoadingFallback label="Loading design system review…" />}>
        <DevDesignSystemReviewPage />
      </React.Suspense>
    );
  }

  if (path === '/' || path === '') {
    return <LandingPage />;
  }

  if (path === '/login') {
    return <LoginPage />;
  }

  if (path.startsWith('/track/')) {
    return (
      <React.Suspense fallback={<RouteLoadingFallback label="Loading shipment tracking…" />}>
        <PublicTrackingPage token={decodeURIComponent(path.slice('/track/'.length))} />
      </React.Suspense>
    );
  }

  if (path.startsWith('/app')) {
    let content: React.ReactNode = <DashboardPage />;
    let pageTitle = 'Operations Dashboard & Control Tower';
    let breadcrumb = 'INTELLIGENCE & OVERSIGHT / CONTROL TOWER';

    if (path === '/app/analytics/inventory' || path.startsWith('/app/analytics/inventory/')) {
      content = <InventoryIntelligencePage />;
      pageTitle = 'Inventory Intelligence & Spatial Analytics';
      breadcrumb = 'INTELLIGENCE & OVERSIGHT / INVENTORY INTELLIGENCE';
    } else if (path === '/app/analytics/slotting' || path.startsWith('/app/analytics/slotting/')) {
      content = <SlottingIntelligencePage />;
      pageTitle = 'Space Utilization, Slotting & Product Affinity';
      breadcrumb = 'INTELLIGENCE & OVERSIGHT / SPACE, SLOTTING & AFFINITY';
    } else if (path === '/app/analytics/workforce' || path.startsWith('/app/analytics/workforce/')) {
      content = <WorkforceIntelligencePage />;
      pageTitle = 'Workforce & Labor Productivity Intelligence';
      breadcrumb = 'INTELLIGENCE & OVERSIGHT / WORKFORCE INTELLIGENCE';
    } else if (path === '/app/analytics/transportation' || path.startsWith('/app/analytics/transportation/')) {
      content = <TransportationIntelligencePage />;
      pageTitle = 'Transportation & Carrier Intelligence';
      breadcrumb = 'INTELLIGENCE & OVERSIGHT / TRANSPORTATION & CARRIER ANALYTICS';
    } else if (path === '/app/analytics/profitability' || path.startsWith('/app/analytics/profitability/')) {
      content = <ProfitabilityIntelligencePage />;
      pageTitle = 'Profitability & Cost-to-Serve Analytics';
      breadcrumb = 'INTELLIGENCE & OVERSIGHT / PROFITABILITY & COST-TO-SERVE';
    } else if (path === '/app/analytics/monitoring' || path.startsWith('/app/analytics/monitoring/')) {
      content = <MonitoringAlertsPage />;
      pageTitle = 'Operational Monitoring & Alerts';
      breadcrumb = 'INTELLIGENCE & OVERSIGHT / MONITORING & ALERTS';
    } else if (path === '/app/analytics/decisions' || path.startsWith('/app/analytics/decisions/')) {
      content = <DecisionIntelligencePage />;
      pageTitle = 'Decision Intelligence & Advisory Action Hub';
      breadcrumb = 'INTELLIGENCE & OVERSIGHT / DECISION INTELLIGENCE';
    } else if (path === '/app/admin/users') {
      content = <UsersPage />;
      pageTitle = 'Users & Security Identities';
      breadcrumb = 'ADMINISTRATION & RBAC / USERS';
    } else if (path === '/app/admin/roles') {
      content = <RolesPage />;
      pageTitle = 'Roles & Fine-Grained Permissions';
      breadcrumb = 'ADMINISTRATION & RBAC / ROLES';
    } else if (path === '/app/admin/clients') {
      content = <ClientsPage />;
      pageTitle = 'Client Tenants & Multi-Tenancy';
      breadcrumb = 'ADMINISTRATION & RBAC / CLIENTS';
    } else if (path === '/app/admin/facilities') {
      content = <FacilitiesPage />;
      pageTitle = 'Authorized Warehouse Facilities';
      breadcrumb = 'ADMINISTRATION & RBAC / FACILITIES';
    } else if (path === '/app/admin/normalization-quarantine') {
      content = <NormalizationQuarantinePage />;
      pageTitle = 'Country Normalization & Quarantine Diagnostics';
      breadcrumb = 'GLOBAL & PLATFORM / COUNTRY QUARANTINE';
    } else if (path === '/app/admin/carriers') {
      content = <CarrierMasterAdminPage />;
      pageTitle = 'Carriers, Zones & Rate Masters';
      breadcrumb = 'GLOBAL & PLATFORM / CARRIERS & ZONES';
    } else if (path === '/app/admin/fleet') {
      content = <FleetAndDispatchPolicyAdminPage />;
      pageTitle = 'Fleet, Driver & Dispatch Policies';
      breadcrumb = 'GLOBAL & PLATFORM / FLEET & DISPATCH POLICIES';
    } else if (path === '/app/admin/integrations') {
      content = <IntegrationHubAdminPage />;
      pageTitle = 'Integration Hub & Credential Vault';
      breadcrumb = 'GLOBAL & PLATFORM / INTEGRATION HUB & VAULT';
    } else if (path === '/app/admin/tax-jurisdictions') {
      content = (
        <TaxMasterAdminPage
          section="jurisdictions"
          requiredPermissions={['global:compliance:view', 'global:compliance:manage', 'global:legal-entities:view', 'global:legal-entities:manage', 'billing:view', 'billing:manage-rates']}
          allowedUserTypes={[UserType.Staff]}
        />
      );
      pageTitle = 'Tax Jurisdictions';
      breadcrumb = 'GLOBAL & PLATFORM / TAX JURISDICTIONS';
    } else if (path === '/app/admin/tax-rate-rules') {
      content = (
        <TaxMasterAdminPage
          section="rules"
          requiredPermissions={['global:compliance:view', 'global:compliance:manage', 'global:legal-entities:view', 'global:legal-entities:manage', 'billing:view', 'billing:manage-rates']}
          allowedUserTypes={[UserType.Staff]}
        />
      );
      pageTitle = 'Tax Rate Rules';
      breadcrumb = 'GLOBAL & PLATFORM / TAX RATE RULES';
    } else if (path === '/app/admin/client-tax-profiles') {
      content = (
        <TaxMasterAdminPage
          section="profiles"
          requiredPermissions={['clients:view', 'billing:view', 'billing:manage-rates', 'global:compliance:view', 'global:compliance:manage']}
          allowedUserTypes={[UserType.Staff, UserType.Client]}
        />
      );
      pageTitle = 'Client Tax Profiles';
      breadcrumb = 'GLOBAL & PLATFORM / CLIENT TAX PROFILES';
    } else if (ADMIN_SCHEMA_ROUTE_MAP.has(path)) {
      const routeEntry = ADMIN_SCHEMA_ROUTE_MAP.get(path)!;
      content = (
        <MetadataAdminPage
          entityName={routeEntry.entityName}
          requiredPermissions={routeEntry.requiredPermissions}
          allowedUserTypes={routeEntry.allowedUserTypes}
        />
      );
      pageTitle = routeEntry.pageTitle;
      breadcrumb = routeEntry.breadcrumb;
    } else if (path === '/app/inbound' || path === '/app/inbound/receiving') {
      content = <ReceivingPage />;
      pageTitle = 'Inbound Goods Receiving';
      breadcrumb = 'OPERATIONAL WORKFLOWS / INBOUND RECEIVING';
    } else if (path === '/app/inbound/putaway') {
      content = <PutawayPage />;
      pageTitle = 'Directed Putaway & Relocation';
      breadcrumb = 'OPERATIONAL WORKFLOWS / DIRECTED PUTAWAY';
    } else if (path === '/app/inventory' || path === '/app/inventory/stock') {
      content = <StockOnHandPage />;
      pageTitle = 'Stock on Hand & Inventory Ledger';
      breadcrumb = 'OPERATIONAL WORKFLOWS / INVENTORY BALANCES';
    } else if (path === '/app/outbound' || path === '/app/outbound/orders') {
      content = <OutboundOrdersPage />;
      pageTitle = 'Outbound Orders & Allocation';
      breadcrumb = 'OPERATIONAL WORKFLOWS / OUTBOUND ORDERS';
    } else if (path === '/app/outbound/waves') {
      content = <PickWavesPage />;
      pageTitle = 'Pick Wave Planning & Release';
      breadcrumb = 'OPERATIONAL WORKFLOWS / PICK WAVES';
    } else if (path === '/app/outbound/picking') {
      content = <PickingWorkstationPage />;
      pageTitle = 'Directed Picking & RF Execution';
      breadcrumb = 'OPERATIONAL WORKFLOWS / DIRECTED PICKING';
    } else if (path === '/app/outbound/packing') {
      content = <PackingWorkstationPage />;
      pageTitle = 'Packing & Cartonization Workbench';
      breadcrumb = 'OPERATIONAL WORKFLOWS / PACKING & LABELS';
    } else if (path === '/app/outbound/shipping') {
      content = <ShipmentConsolidationPage />;
      pageTitle = 'Shipment Consolidation & BOL';
      breadcrumb = 'OPERATIONAL WORKFLOWS / SHIPMENT CONSOLIDATION';
    } else if (path === '/app/transportation' || path === '/app/transportation/dispatch') {
      content = <DispatchAndCourierPage />;
      pageTitle = 'Dispatch, Tracking & Courier Operations';
      breadcrumb = 'OPERATIONAL WORKFLOWS / DISPATCH & COURIER';
    } else if (path === '/app/billing') {
      content = <BillingWorkbenchPage />;
      pageTitle = 'Billing, Tax & CBMS Workbench';
      breadcrumb = 'OPERATIONAL WORKFLOWS / BILLING & INVOICING';
    }

    return (
      <ProtectedRoute>
        <AppShell pageTitle={pageTitle} breadcrumb={breadcrumb}>
          <React.Suspense fallback={<RouteLoadingFallback />}>
            {content}
          </React.Suspense>
        </AppShell>
      </ProtectedRoute>
    );
  }

  // Fallback to landing page for unmatched route
  return <LandingPage />;
};

export const App: React.FC = () => {
  return (
    <RouterProvider>
      <AuthProvider>
        <FacilityProvider>
          <AppRoutes />
          <NexusToaster />
        </FacilityProvider>
      </AuthProvider>
    </RouterProvider>
  );
};
