import React from 'react';
import { RouterProvider, useRouter } from './context/RouterContext';
import { AuthProvider, useAuth } from './context/AuthContext';
import { FacilityProvider } from './context/FacilityContext';
import { LandingPage } from './pages/LandingPage';
import { LoginPage } from './pages/auth/LoginPage';
import { AppShell } from './components/layout/AppShell';
import { ProtectedRoute } from './components/auth/ProtectedRoute';
import { DashboardPage } from './pages/DashboardPage';
import { UsersPage } from './pages/admin/UsersPage';
import { RolesPage } from './pages/admin/RolesPage';
import { ClientsPage } from './pages/admin/ClientsPage';
import { FacilitiesPage } from './pages/admin/FacilitiesPage';
import { NormalizationQuarantinePage } from './pages/admin/NormalizationQuarantinePage';
import { MetadataAdminPage } from './pages/admin/MetadataAdminPage';
import { ADMIN_SCHEMA_ROUTE_MAP } from './config/adminRoutes';
import { ReceivingPage } from './pages/inbound/ReceivingPage';
import { PutawayPage } from './pages/inbound/PutawayPage';
import { StockOnHandPage } from './pages/inventory/StockOnHandPage';
import { OutboundOrdersPage } from './pages/outbound/OutboundOrdersPage';
import { PickWavesPage } from './pages/outbound/PickWavesPage';
import { PickingWorkstationPage } from './pages/outbound/PickingWorkstationPage';
import { PackingWorkstationPage } from './pages/outbound/PackingWorkstationPage';
import { ShipmentConsolidationPage } from './pages/outbound/ShipmentConsolidationPage';
import { DispatchAndCourierPage } from './pages/transportation/DispatchAndCourierPage';
import { BillingWorkbenchPage } from './pages/billing/BillingWorkbenchPage';
import { TaxMasterAdminPage } from './pages/admin/TaxMasterAdminPage';
import { CarrierMasterAdminPage } from './pages/admin/CarrierMasterAdminPage';
import { FleetAndDispatchPolicyAdminPage } from './pages/admin/FleetAndDispatchPolicyAdminPage';
import { IntegrationHubAdminPage } from './pages/admin/IntegrationHubAdminPage';
import { PublicTrackingPage } from './pages/transportation/PublicTrackingPage';
import { InventoryIntelligencePage } from './pages/analytics/InventoryIntelligencePage';
import { SlottingIntelligencePage } from './pages/analytics/SlottingIntelligencePage';
import { WorkforceIntelligencePage } from './pages/analytics/WorkforceIntelligencePage';
import { TransportationIntelligencePage } from './pages/analytics/Transportation/TransportationIntelligencePage';
import { ProfitabilityIntelligencePage } from './pages/analytics/Profitability/ProfitabilityIntelligencePage';
import { MonitoringAlertsPage } from './pages/analytics/Monitoring/MonitoringAlertsPage';
import { DecisionIntelligencePage } from './pages/analytics/Decisions/DecisionIntelligencePage';
import { UserType } from './types/auth';
import './styles/base.css';

const DevDesignSystemReviewPage = import.meta.env.DEV
  ? React.lazy(() =>
      import('./pages/dev/DesignSystemReviewPage').then((m) => ({
        default: m.DesignSystemReviewPage,
      }))
    )
  : null;

const AppRoutes: React.FC = () => {
  const { path } = useRouter();

  if (import.meta.env.DEV && DevDesignSystemReviewPage && path === '/__dev/design-system') {
    return (
      <React.Suspense fallback={<div style={{ padding: 24 }}>Loading design system review…</div>}>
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
    return <PublicTrackingPage token={decodeURIComponent(path.slice('/track/'.length))} />;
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
          {content}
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
        </FacilityProvider>
      </AuthProvider>
    </RouterProvider>
  );
};
