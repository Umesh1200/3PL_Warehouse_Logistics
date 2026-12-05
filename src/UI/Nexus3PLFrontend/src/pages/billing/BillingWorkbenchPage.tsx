import React, { useEffect, useRef, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { useOptionalFacility } from '../../context/FacilityContext';
import { PermissionGuard } from '../../components/auth/PermissionGuard';
import { AppIcon } from '../../components/common/AppIcon';
import { adminApi } from '../../services/adminApi';

interface ClientOption {
  id: string;
  accountCode: string;
  companyName: string;
}
import { requestManager } from '../../services/apiClient';
import { RateCardsPanel } from '../../components/billing/RateCardsPanel';
import { BillingPeriodsAndRunsPanel } from '../../components/billing/BillingPeriodsAndRunsPanel';
import { InvoicesAndDisputesPanel } from '../../components/billing/InvoicesAndDisputesPanel';
import { PaymentsAndArPanel } from '../../components/billing/PaymentsAndArPanel';
import { CbmsQueuePanel } from '../../components/billing/CbmsQueuePanel';
import { TaxMastersPanel } from '../../components/billing/TaxMastersPanel';
import { isAbortError } from '../../utils/billingFormatters';
import '../../styles/billing.css';

type BillingTabId =
  | 'rate-cards'
  | 'periods-runs'
  | 'invoices-disputes'
  | 'payments-ar'
  | 'cbms-queue'
  | 'tax-masters';

export const BillingWorkbenchPage: React.FC = () => {
  const { user, isStaff, isClient, isSuperAdmin, hasAnyPermission } = useAuth();
  const facilityCtx = useOptionalFacility();
  const activeFacility = facilityCtx?.activeFacility ?? null;

  const canViewBilling = hasAnyPermission(['billing:view', 'billing:manage-rates', 'billing:generate-invoices']);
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
  const [selectedClientId, setSelectedClientId] = useState<string>(isClient && user?.tenantId ? user.tenantId : '');
  const [clientsLoading, setClientsLoading] = useState(false);

  const [activeTab, setActiveTab] = useState<BillingTabId>('invoices-disputes');
  const [cbmsTargetInvoiceId, setCbmsTargetInvoiceId] = useState<string | null>(null);

  // Monotonically increasing generation counter incremented on ANY facility or client scope change
  const [scopeGeneration, setScopeGeneration] = useState(1);
  const prevFacilityIdRef = useRef<string | null>(activeFacility?.id ?? null);

  const effectiveClientId = isClient ? (user?.tenantId ?? null) : (selectedClientId || null);
  const effectiveFacilityId = activeFacility?.id ?? null;

  // Detect activeFacility changes and immediately increment scopeGeneration & clear stale state
  useEffect(() => {
    const nextFacId = activeFacility?.id ?? null;
    if (prevFacilityIdRef.current !== nextFacId) {
      prevFacilityIdRef.current = nextFacId;
      requestManager.abortScope('route');
      setCbmsTargetInvoiceId(null);
      setScopeGeneration((g) => g + 1);
    }
  }, [activeFacility?.id]);

  // Load authorized clients list for Staff
  useEffect(() => {
    if (!isStaff || !canViewBilling) return;
    const ac = new AbortController();
    setClientsLoading(true);
    adminApi
      .getClients({ pageSize: 100 }, ac.signal)
      .then((res) => {
        setClients(res.items ?? []);
      })
      .catch((err) => {
        if (!isAbortError(err)) {
          setClients([]);
        }
      })
      .finally(() => setClientsLoading(false));

    return () => ac.abort();
  }, [isStaff, canViewBilling]);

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
    { id: 'payments-ar', label: 'Payments & AR', visible: isClient || isSuperAdmin || isStaff },
    { id: 'cbms-queue', label: 'CBMS Readiness & Queue', visible: true },
    { id: 'tax-masters', label: 'Tax & Financial Masters', visible: canViewTaxMasters },
  ];

  const visibleTabs = tabs.filter((t) => t.visible);

  return (
    <PermissionGuard
      requiredPermissions={['billing:view', 'billing:manage-rates', 'billing:generate-invoices']}
    >
      <div className="billing-workbench" data-testid="billing-workbench">
        {/* Authorized Scope Bar */}
        <div className="billing-scope-bar">
          <div className="billing-scope-controls">
            {isStaff ? (
              <div className="billing-scope-field">
                <label className="field-label" htmlFor="billing-client-select">
                  Client Tenant Scope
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
            ) : (
              <div className="billing-scope-field">
                <span className="field-label">Client Tenant</span>
                <div style={{ fontWeight: 600, fontSize: '0.9rem', padding: '8px 0' }}>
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
            <span>Scope Gen #{scopeGeneration}</span>
          </div>
        </div>

        {/* Workbench Tab Bar */}
        <div className="billing-tabs" role="tablist" aria-label="Billing workbench sections">
          {visibleTabs.map((t) => (
            <button
              key={t.id}
              type="button"
              role="tab"
              aria-selected={activeTab === t.id}
              className={`billing-tab-btn ${activeTab === t.id ? 'active' : ''}`}
              onClick={() => setActiveTab(t.id)}
            >
              {t.label}
            </button>
          ))}
        </div>

        {/* Active Panel */}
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
          />
        )}

        {activeTab === 'periods-runs' && isStaff && (
          <BillingPeriodsAndRunsPanel
            clientId={effectiveClientId}
            facilityId={effectiveFacilityId}
            scopeGeneration={scopeGeneration}
            onBillingCommitted={() => {
              // Refresh cue handled by user switching to Invoices or CBMS tab
            }}
          />
        )}

        {activeTab === 'payments-ar' && (
          <PaymentsAndArPanel
            clientId={effectiveClientId}
            scopeGeneration={scopeGeneration}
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
    </PermissionGuard>
  );
};
