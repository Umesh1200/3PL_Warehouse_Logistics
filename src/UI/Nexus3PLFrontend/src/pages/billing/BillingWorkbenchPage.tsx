import React, { useEffect, useRef, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { useOptionalFacility } from '../../context/FacilityContext';
import { PermissionGuard } from '../../components/auth/PermissionGuard';
import { AppIcon } from '../../components/common/AppIcon';
import { adminApi } from '../../services/adminApi';
import { requestManager } from '../../services/apiClient';
import { RateCardsPanel } from '../../components/billing/RateCardsPanel';
import { BillingPeriodsAndRunsPanel } from '../../components/billing/BillingPeriodsAndRunsPanel';
import { InvoicesAndDisputesPanel } from '../../components/billing/InvoicesAndDisputesPanel';
import { PaymentsAndArPanel } from '../../components/billing/PaymentsAndArPanel';
import { CbmsQueuePanel } from '../../components/billing/CbmsQueuePanel';
import { TaxMastersPanel } from '../../components/billing/TaxMastersPanel';
import { isAbortError } from '../../utils/billingFormatters';
import '../../styles/billing.css';

interface ClientOption {
  id: string;
  accountCode: string;
  companyName: string;
  currency?: string;
}

type BillingTabId =
  | 'rate-cards'
  | 'periods-runs'
  | 'invoices-disputes'
  | 'payments-ar'
  | 'cbms-queue'
  | 'tax-masters';

const CLIENT_PAGE_SIZE = 50;

export const BillingWorkbenchPage: React.FC = () => {
  const { user, isStaff, isClient, isSuperAdmin, hasAnyPermission } = useAuth();
  const facilityCtx = useOptionalFacility();
  const activeFacility = facilityCtx?.activeFacility ?? null;

  const canViewBilling = hasAnyPermission(['billing:view', 'billing:manage-rates', 'billing:generate-invoices']);
  const canViewPayments =
    isClient ||
    isSuperAdmin ||
    (isStaff && hasAnyPermission(['billing:view', 'billing:generate-invoices']));
  const canViewTaxMasters =
    isStaff &&
    hasAnyPermission([
      'global:compliance:view',
      'global:compliance:manage',
      'global:legal-entities:view',
      'global:legal-entities:manage',
      'global:fx-rates:view',
      'global:fx-rates:manage',
      'billing:manage-rates',
    ]);

  // Staff select a client explicitly (never defaulting to an unauthorized client);
  // Client portal users are locked to their own tenantId.
  const [clients, setClients] = useState<ClientOption[]>([]);
  const [clientTotalCount, setClientTotalCount] = useState(0);
  const [clientPage, setClientPage] = useState(1);
  const [clientSearch, setClientSearch] = useState('');
  const [selectedClientId, setSelectedClientId] = useState<string>(isClient && user?.tenantId ? user.tenantId : '');
  const [clientsLoading, setClientsLoading] = useState(false);

  const [activeTab, setActiveTab] = useState<BillingTabId>('invoices-disputes');
  const [cbmsTargetInvoiceId, setCbmsTargetInvoiceId] = useState<string | null>(null);

  // Monotonically increasing generation counter incremented on ANY facility or client scope change
  const [scopeGeneration, setScopeGeneration] = useState(1);
  const prevFacilityIdRef = useRef<string | null>(activeFacility?.id ?? null);
  const clientFetchGenRef = useRef(0);

  const effectiveClientId = isClient ? (user?.tenantId ?? null) : (selectedClientId || null);
  const effectiveFacilityId = activeFacility?.id ?? null;
  const selectedClient = clients.find((c) => c.id === effectiveClientId) ?? null;

  // Detect activeFacility changes, clear stale client selection & increment scopeGeneration immediately
  useEffect(() => {
    const nextFacId = activeFacility?.id ?? null;
    if (prevFacilityIdRef.current !== nextFacId) {
      prevFacilityIdRef.current = nextFacId;
      requestManager.abortScope('route');
      setClients([]);
      setClientTotalCount(0);
      setClientPage(1);
      if (isStaff) {
        setSelectedClientId('');
      }
      setCbmsTargetInvoiceId(null);
      setScopeGeneration((g) => g + 1);
    }
  }, [activeFacility?.id, isStaff]);

  // Refresh authorized clients list whenever facility, search, or client page changes
  useEffect(() => {
    if (!isStaff || !canViewBilling) return;
    const ac = new AbortController();
    const fetchGen = ++clientFetchGenRef.current;
    setClientsLoading(true);

    adminApi
      .getClients(
        {
          pageNumber: clientPage,
          pageSize: CLIENT_PAGE_SIZE,
          searchTerm: clientSearch.trim() || undefined,
        },
        ac.signal,
      )
      .then((res) => {
        if (clientFetchGenRef.current !== fetchGen) return;
        const items = res.items ?? [];
        setClients(items);
        setClientTotalCount(res.totalCount ?? items.length);
        // Revalidate selectedClientId when un-searched page 1 loads
        if (!clientSearch.trim() && clientPage === 1 && selectedClientId && !items.some((c) => c.id === selectedClientId)) {
          setSelectedClientId('');
          setScopeGeneration((g) => g + 1);
        }
      })
      .catch((err) => {
        if (clientFetchGenRef.current !== fetchGen || isAbortError(err)) return;
        setClients([]);
        setClientTotalCount(0);
      })
      .finally(() => {
        if (clientFetchGenRef.current === fetchGen) {
          setClientsLoading(false);
        }
      });

    return () => ac.abort();
  }, [isStaff, canViewBilling, effectiveFacilityId, clientPage, clientSearch]);

  const handleClientChange = (nextClientId: string) => {
    requestManager.abortScope('route');
    setSelectedClientId(nextClientId);
    setCbmsTargetInvoiceId(null);
    setScopeGeneration((g) => g + 1);
  };

  const tabs: Array<{ id: BillingTabId; label: string; visible: boolean }> = [
    { id: 'invoices-disputes', label: 'Invoices, Credit Notes & Disputes', visible: true },
    { id: 'rate-cards', label: 'Rate Cards & Schedules', visible: true },
    { id: 'periods-runs', label: 'Billing Periods & Runs', visible: isStaff },
    { id: 'payments-ar', label: 'Payments & AR', visible: canViewPayments },
    { id: 'cbms-queue', label: 'CBMS Readiness & Queue', visible: true },
    { id: 'tax-masters', label: 'Tax & Financial Masters', visible: canViewTaxMasters },
  ];

  const visibleTabs = tabs.filter((t) => t.visible);

  const handleTabKeyDown = (e: React.KeyboardEvent<HTMLDivElement>) => {
    const idx = visibleTabs.findIndex((t) => t.id === activeTab);
    if (idx < 0 || visibleTabs.length === 0) return;

    let nextIdx = -1;
    if (e.key === 'ArrowRight') {
      nextIdx = (idx + 1) % visibleTabs.length;
    } else if (e.key === 'ArrowLeft') {
      nextIdx = (idx - 1 + visibleTabs.length) % visibleTabs.length;
    } else if (e.key === 'Home') {
      nextIdx = 0;
    } else if (e.key === 'End') {
      nextIdx = visibleTabs.length - 1;
    } else {
      return;
    }

    e.preventDefault();
    const nextTab = visibleTabs[nextIdx];
    setActiveTab(nextTab.id);
    const btn = document.getElementById(`billing-tab-${nextTab.id}`);
    btn?.focus();
  };

  return (
    <PermissionGuard
      requiredPermissions={['billing:view', 'billing:manage-rates', 'billing:generate-invoices']}
    >
      <div className="billing-workbench" data-testid="billing-workbench">
        {/* Authorized Scope Bar */}
        <div className="billing-scope-bar">
          <div className="billing-scope-controls">
            {isStaff ? (
              <>
                <div className="billing-scope-field" style={{ maxWidth: 200, minWidth: 160 }}>
                  <label className="field-label" htmlFor="billing-client-search">
                    Search Clients
                  </label>
                  <input
                    id="billing-client-search"
                    className="form-input"
                    placeholder="Filter by code/name..."
                    value={clientSearch}
                    onChange={(e) => {
                      setClientSearch(e.target.value);
                      setClientPage(1);
                    }}
                  />
                </div>
                <div className="billing-scope-field">
                  <label className="field-label" htmlFor="billing-client-select">
                    Client Tenant Scope ({clientTotalCount} authorized)
                  </label>
                  <select
                    id="billing-client-select"
                    data-testid="billing-client-select"
                    className="form-select"
                    value={selectedClientId}
                    onChange={(e) => handleClientChange(e.target.value)}
                    disabled={clientsLoading}
                  >
                    <option value="">
                      {clientsLoading ? 'Loading authorized clients...' : '-- Select Client Tenant --'}
                    </option>
                    {clients.map((c) => (
                      <option key={c.id} value={c.id}>
                        {c.accountCode} — {c.companyName}
                      </option>
                    ))}
                  </select>
                </div>
                {clientTotalCount > CLIENT_PAGE_SIZE && (
                  <div className="billing-actions-row">
                    <button
                      type="button"
                      className="btn btn-secondary billing-btn-sm"
                      disabled={clientPage <= 1 || clientsLoading}
                      onClick={() => setClientPage((p) => Math.max(1, p - 1))}
                    >
                      Prev Clients
                    </button>
                    <button
                      type="button"
                      className="btn btn-secondary billing-btn-sm"
                      disabled={clientPage * CLIENT_PAGE_SIZE >= clientTotalCount || clientsLoading}
                      onClick={() => setClientPage((p) => p + 1)}
                    >
                      Next Clients
                    </button>
                  </div>
                )}
              </>
            ) : (
              <div className="billing-scope-field">
                <span className="field-label">Client Tenant</span>
                <div className="billing-scope-readonly">
                  {user?.companyName || user?.tenantId || 'Current Client'} (Read-Only Portal)
                </div>
              </div>
            )}

            <div className="billing-scope-meta">
              <AppIcon name="Warehouse" size={16} />
              <span>
                Facility Scope:{' '}
                <strong>
                  {activeFacility ? `${activeFacility.facilityCode} (${activeFacility.countryCode})` : 'All / Client-Wide'}
                </strong>
              </span>
            </div>
          </div>

          <div className="billing-scope-meta">
            <span className="billing-scope-gen">Scope Gen #{scopeGeneration}</span>
          </div>
        </div>

        {/* Workbench Tab Bar */}
        <div
          className="billing-tabs"
          role="tablist"
          aria-label="Billing workbench sections"
          onKeyDown={handleTabKeyDown}
        >
          {visibleTabs.map((t) => (
            <button
              key={t.id}
              id={`billing-tab-${t.id}`}
              type="button"
              role="tab"
              aria-selected={activeTab === t.id}
              aria-controls={`billing-panel-${t.id}`}
              tabIndex={activeTab === t.id ? 0 : -1}
              className={`billing-tab-btn ${activeTab === t.id ? 'active' : ''}`}
              onClick={() => setActiveTab(t.id)}
            >
              {t.label}
            </button>
          ))}
        </div>

        {/* Active Panel */}
        <div
          id={`billing-panel-${activeTab}`}
          role="tabpanel"
          aria-labelledby={`billing-tab-${activeTab}`}
          className="billing-panel-tabpanel"
        >
          {activeTab === 'invoices-disputes' && (
            <InvoicesAndDisputesPanel
              clientId={effectiveClientId}
              facilityId={effectiveFacilityId}
              scopeGeneration={scopeGeneration}
              onInspectCbmsInvoice={(invoiceId) => {
                setCbmsTargetInvoiceId(invoiceId);
                setActiveTab('cbms-queue');
              }}
            />
          )}

          {activeTab === 'rate-cards' && (
            <RateCardsPanel
              clientId={effectiveClientId}
              facilityId={effectiveFacilityId}
              scopeGeneration={scopeGeneration}
              clientCurrency={selectedClient?.currency ?? null}
            />
          )}

          {activeTab === 'periods-runs' && isStaff && (
            <BillingPeriodsAndRunsPanel
              clientId={effectiveClientId}
              facilityId={effectiveFacilityId}
              scopeGeneration={scopeGeneration}
            />
          )}

          {activeTab === 'payments-ar' && canViewPayments && (
            <PaymentsAndArPanel
              clientId={effectiveClientId}
              scopeGeneration={scopeGeneration}
              clientCurrency={selectedClient?.currency ?? null}
            />
          )}

          {activeTab === 'cbms-queue' && (
            <CbmsQueuePanel
              clientId={effectiveClientId}
              facilityId={effectiveFacilityId}
              scopeGeneration={scopeGeneration}
              initialInvoiceIdForReadiness={cbmsTargetInvoiceId}
            />
          )}

          {activeTab === 'tax-masters' && canViewTaxMasters && (
            <TaxMastersPanel
              clientId={effectiveClientId}
              scopeGeneration={scopeGeneration}
            />
          )}
        </div>
      </div>
    </PermissionGuard>
  );
};
