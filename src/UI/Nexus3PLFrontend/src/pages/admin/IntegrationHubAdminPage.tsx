import React, { useCallback, useEffect, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { useFacility } from '../../context/FacilityContext';
import { PermissionGuard } from '../../components/auth/PermissionGuard';
import { Modal } from '../../components/common/Modal';
import { BillingAlert, BillingStatusBadge, ConfirmActionModal } from '../../components/billing/BillingShared';
import { Alert } from '../../components/ui';
import { integrationsApi } from '../../services/integrationsApi';
import { UserType } from '../../types/auth';
import type {
  ExternalCodeMappingDto,
  ExternalConnectorDescriptorDto,
  IntegrationConnectionDto,
  IntegrationOutboxAuditLogDto,
  IntegrationOutboxEventDto,
  IntegrationOutboxMetricsDto,
  SecretAccessAuditLogDto,
  VaultedCredentialDto,
  VaultHealthStatusDto,
} from '../../types/integrations';
import '../../styles/billing.css';
import '../../styles/admin-mdm.css';

type ActiveTab = 'connections' | 'credentials' | 'mappings' | 'outbox' | 'connectors';

const CATEGORY_OPTIONS = [
  { value: 5, label: 'ERP' },
  { value: 6, label: 'E-Commerce' },
  { value: 7, label: 'Webhook' },
  { value: 1, label: 'Carrier (Platform)' },
  { value: 2, label: 'Statutory CBMS (Gated MDM-5.2)' },
  { value: 3, label: 'Statutory VCTS (Gated MDM-5.2)' },
  { value: 4, label: 'Statutory FX (Gated MDM-5.2)' },
  { value: 8, label: 'Storage (Platform)' },
  { value: 9, label: 'Custom' },
];

const ENV_OPTIONS = [
  { value: 1, label: 'Sandbox' },
  { value: 2, label: 'Staging' },
  { value: 3, label: 'Production' },
];

const AUTH_TYPE_OPTIONS = [
  { value: 1, label: 'API Key' },
  { value: 2, label: 'HMAC Shared Secret' },
  { value: 3, label: 'OAuth2 Client Credentials' },
  { value: 4, label: 'Mutual TLS' },
  { value: 5, label: 'Bearer Token' },
  { value: 6, label: 'Basic Auth' },
  { value: 7, label: 'None' },
];

const NAMESPACE_OPTIONS = [
  { value: 1, label: 'CarrierService' },
  { value: 2, label: 'WarehouseCode' },
  { value: 3, label: 'SkuCode' },
  { value: 4, label: 'StatusCode' },
  { value: 5, label: 'TaxCode' },
  { value: 6, label: 'FacilityCode' },
  { value: 7, label: 'OrderType' },
  { value: 8, label: 'Custom' },
];

const DIRECTION_OPTIONS = [
  { value: 3, label: 'Bidirectional' },
  { value: 2, label: 'Outbound' },
  { value: 1, label: 'Inbound' },
];

function labelOf(val: string | number | null | undefined, map?: Record<number, string>): string {
  if (val === null || val === undefined) return '—';
  if (typeof val === 'number' && map && map[val]) return map[val];
  return String(val);
}

const STATUS_MAP: Record<number, string> = { 1: 'Draft', 2: 'Active', 3: 'Suspended', 4: 'Retired' };
const CAT_MAP: Record<number, string> = {
  1: 'Carrier', 2: 'StatutoryCbms', 3: 'StatutoryVcts', 4: 'StatutoryFx',
  5: 'Erp', 6: 'Ecommerce', 7: 'Webhook', 8: 'Storage', 9: 'Custom',
};
const ENV_MAP: Record<number, string> = { 1: 'Sandbox', 2: 'Staging', 3: 'Production' };
const SLOT_MAP: Record<number, string> = { 1: 'Primary', 2: 'Secondary' };
const CRED_STATUS_MAP: Record<number, string> = { 1: 'Active', 2: 'RotatingOverlap', 3: 'Expired', 4: 'Revoked' };
const OUTBOX_STATUS_MAP: Record<number, string> = {
  1: 'Pending', 2: 'Processing', 3: 'Succeeded', 4: 'FailedRetryable', 5: 'DeadLettered', 6: 'Cancelled',
};
const NS_MAP: Record<number, string> = {
  1: 'CarrierService', 2: 'WarehouseCode', 3: 'SkuCode', 4: 'StatusCode',
  5: 'TaxCode', 6: 'FacilityCode', 7: 'OrderType', 8: 'Custom',
};
const DIR_MAP: Record<number, string> = { 1: 'Inbound', 2: 'Outbound', 3: 'Bidirectional' };
const MAP_STATUS_MAP: Record<number, string> = { 1: 'Active', 2: 'Inactive', 3: 'Deprecated' };
const VAULT_PROVIDER_MAP: Record<number, string> = {
  1: 'LocalEncryptedDev', 2: 'AwsSecretsManager', 3: 'AzureKeyVault', 4: 'HashiCorpVault',
};
const PLATFORM_CATEGORY_IDS = new Set([1, 2, 3, 4, 8]);

export const IntegrationHubAdminPage: React.FC = () => {
  const { user, isSuperAdmin, hasPermission, hasAnyPermission } = useAuth();
  const { activeFacility } = useFacility();

  const isStaff = user?.userType === UserType.Staff;
  const isDriver = user?.userType === UserType.Driver;
  const canManageConnections = isSuperAdmin || hasPermission('integrations:manage');
  const canManageCreds = isSuperAdmin || hasAnyPermission(['integrations:credentials:manage', 'integrations:manage']);
  const canRotateCreds = isSuperAdmin || hasAnyPermission(['integrations:credentials:rotate', 'integrations:credentials:manage']);
  const canReplayOutbox = isSuperAdmin || hasPermission('integrations:outbox:replay');

  const [tab, setTab] = useState<ActiveTab>('connections');
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [feedback, setFeedback] = useState<{ type: 'success' | 'error' | 'warning'; message: string } | null>(null);

  const [vaultHealth, setVaultHealth] = useState<VaultHealthStatusDto | null>(null);
  const [connections, setConnections] = useState<IntegrationConnectionDto[]>([]);
  const [selectedConnId, setSelectedConnId] = useState<string>('');
  const [credentials, setCredentials] = useState<VaultedCredentialDto[]>([]);
  const [secretAudits, setSecretAudits] = useState<SecretAccessAuditLogDto[]>([]);
  const [mappings, setMappings] = useState<ExternalCodeMappingDto[]>([]);
  const [outboxEvents, setOutboxEvents] = useState<IntegrationOutboxEventDto[]>([]);
  const [outboxMetrics, setOutboxMetrics] = useState<IntegrationOutboxMetricsDto | null>(null);
  const [outboxStatusFilter, setOutboxStatusFilter] = useState<string>('');
  const [connectorCatalog, setConnectorCatalog] = useState<ExternalConnectorDescriptorDto[]>([]);

  // Connection Create/Edit Modal
  const [connModalOpen, setConnModalOpen] = useState(false);
  const [editingConn, setEditingConn] = useState<IntegrationConnectionDto | null>(null);
  const [connForm, setConnForm] = useState({
    connectionCode: '',
    name: '',
    category: 5,
    providerCode: '',
    environment: 1,
    authType: 1,
    countryCode: '',
    baseEndpointUrl: '',
    timeoutSeconds: '30',
    maxRetryAttempts: '5',
    baseBackoffSeconds: '30',
    notes: '',
  });

  // Credential Modals
  const [storeCredOpen, setStoreCredOpen] = useState(false);
  const [storeCredForm, setStoreCredForm] = useState({ credentialName: 'API_KEY', plaintextSecret: '' });

  const [rotateCredOpen, setRotateCredOpen] = useState(false);
  const [rotateCredForm, setRotateCredForm] = useState({
    credentialName: 'API_KEY',
    newPlaintextSecret: '',
    overlapWindowHours: '24',
    reason: '',
  });

  // Mapping Modal
  const [mapModalOpen, setMapModalOpen] = useState(false);
  const [mapForm, setMapForm] = useState({
    namespace: 1,
    internalEntityType: 'CarrierService',
    internalCode: '',
    externalCode: '',
    direction: 3,
    notes: '',
  });

  // Outbox Audit Drawer Modal
  const [auditModalEvent, setAuditModalEvent] = useState<IntegrationOutboxEventDto | null>(null);
  const [outboxAudits, setOutboxAudits] = useState<IntegrationOutboxAuditLogDto[]>([]);

  // Accessible ConfirmActionModal state
  const [confirmState, setConfirmState] = useState<{
    isOpen: boolean;
    title: string;
    subtitle?: string;
    description: string;
    confirmLabel: string;
    confirmTone: 'primary' | 'danger';
    requireReason: boolean;
    boundContextKey: string;
    onExecute: (reason?: string) => Promise<void>;
  } | null>(null);

  const closeConnModal = useCallback(() => { setConnModalOpen(false); setEditingConn(null); }, []);
  const closeStoreCredModal = useCallback(() => {
    setStoreCredOpen(false);
    setStoreCredForm({ credentialName: 'API_KEY', plaintextSecret: '' });
  }, []);
  const closeRotateCredModal = useCallback(() => {
    setRotateCredOpen(false);
    setRotateCredForm({ credentialName: 'API_KEY', newPlaintextSecret: '', overlapWindowHours: '24', reason: '' });
  }, []);
  const closeMapModal = useCallback(() => setMapModalOpen(false), []);
  const closeAuditModal = useCallback(() => { setAuditModalEvent(null); setOutboxAudits([]); }, []);
  const closeConfirm = useCallback(() => setConfirmState(null), []);

  const loadConnectionsAndVault = useCallback(async () => {
    setLoading(true);
    try {
      const [vaultRes, connRes, catalogRes] = await Promise.all([
        integrationsApi.getVaultStatus().catch(() => null),
        integrationsApi.listConnections({ facilityId: activeFacility?.id }),
        integrationsApi.getConnectorCatalog().catch(() => []),
      ]);
      setVaultHealth(vaultRes);
      setConnections(connRes);
      setConnectorCatalog(catalogRes);
      setSelectedConnId((prev) => (prev && connRes.some((c) => c.id === prev) ? prev : connRes[0]?.id || ''));
    } catch (err) {
      setFeedback({ type: 'error', message: err instanceof Error ? err.message : 'Failed to load Integration Hub data.' });
    } finally {
      setLoading(false);
    }
  }, [activeFacility?.id]);

  const loadCredentialsAndMappings = useCallback(async (connId: string) => {
    if (!connId) {
      setCredentials([]);
      setSecretAudits([]);
      setMappings([]);
      return;
    }
    try {
      const [creds, audits, maps] = await Promise.all([
        integrationsApi.listCredentials(connId).catch(() => []),
        integrationsApi.listSecretAuditLogs(connId, 30).catch(() => []),
        integrationsApi.listMappings(connId).catch(() => []),
      ]);
      setCredentials(creds);
      setSecretAudits(audits);
      setMappings(maps);
    } catch (err) {
      setFeedback({ type: 'error', message: err instanceof Error ? err.message : 'Failed to load connection details.' });
    }
  }, []);

  const loadOutbox = useCallback(async () => {
    try {
      const [events, metrics] = await Promise.all([
        integrationsApi.listOutboxEvents({
          connectionId: selectedConnId || undefined,
          status: outboxStatusFilter || undefined,
          limit: 100,
        }),
        integrationsApi.getOutboxMetrics(selectedConnId || undefined),
      ]);
      setOutboxEvents(events);
      setOutboxMetrics(metrics);
    } catch (err) {
      setFeedback({ type: 'error', message: err instanceof Error ? err.message : 'Failed to load Outbox / DLQ data.' });
    }
  }, [selectedConnId, outboxStatusFilter]);

  useEffect(() => {
    if (!isDriver) {
      void loadConnectionsAndVault();
    }
  }, [isDriver, loadConnectionsAndVault]);

  useEffect(() => {
    if (!isDriver && selectedConnId) {
      void loadCredentialsAndMappings(selectedConnId);
    }
  }, [isDriver, selectedConnId, loadCredentialsAndMappings]);

  useEffect(() => {
    if (!isDriver && tab === 'outbox') {
      void loadOutbox();
    }
  }, [isDriver, tab, loadOutbox]);

  if (isDriver) {
    return (
      <div className="outbound-forbidden-card" role="alert" data-testid="integrations-forbidden">
        <h2>403 Forbidden</h2>
        <p>Driver accounts are prohibited from accessing Integration Hub, Credential Vault, or Outbox administration.</p>
      </div>
    );
  }

  const handleSaveConnection = async (e: React.FormEvent) => {
    e.preventDefault();
    if (busy) return;
    setBusy(true);
    setFeedback(null);
    try {
      if (editingConn) {
        await integrationsApi.updateConnection(editingConn.id, {
          name: connForm.name.trim(),
          providerCode: connForm.providerCode.trim(),
          authType: Number(connForm.authType),
          countryCode: connForm.countryCode.trim() || null,
          facilityId: editingConn.facilityId ?? null,
          clientId: editingConn.clientId ?? null,
          baseEndpointUrl: connForm.baseEndpointUrl.trim() || null,
          timeoutSeconds: Number(connForm.timeoutSeconds) || 30,
          maxRetryAttempts: Number(connForm.maxRetryAttempts) || 5,
          baseBackoffSeconds: Number(connForm.baseBackoffSeconds) || 30,
          notes: connForm.notes.trim() || null,
          expectedConfigRevision: editingConn.configRevision,
        });
        setFeedback({ type: 'success', message: `Connection ${editingConn.connectionCode} updated.` });
      } else {
        const created = await integrationsApi.createConnection({
          connectionCode: connForm.connectionCode.trim(),
          name: connForm.name.trim(),
          category: Number(connForm.category),
          providerCode: connForm.providerCode.trim(),
          environment: Number(connForm.environment),
          authType: Number(connForm.authType),
          countryCode: connForm.countryCode.trim() || null,
          facilityId: activeFacility?.id || null,
          clientId: user?.userType === UserType.Client ? (user.tenantId || null) : null,
          baseEndpointUrl: connForm.baseEndpointUrl.trim() || null,
          timeoutSeconds: Number(connForm.timeoutSeconds) || 30,
          maxRetryAttempts: Number(connForm.maxRetryAttempts) || 5,
          baseBackoffSeconds: Number(connForm.baseBackoffSeconds) || 30,
          notes: connForm.notes.trim() || null,
        });
        setSelectedConnId(created.id);
        setFeedback({ type: 'success', message: `Connection ${created.connectionCode} created in Draft.` });
      }
      closeConnModal();
      await loadConnectionsAndVault();
    } catch (err) {
      setFeedback({ type: 'error', message: err instanceof Error ? err.message : 'Failed to save connection.' });
    } finally {
      setBusy(false);
    }
  };

  const handleStoreCredential = async (e: React.FormEvent) => {
    e.preventDefault();
    if (busy || !selectedConnId) return;
    setBusy(true);
    setFeedback(null);
    try {
      const created = await integrationsApi.storeCredential(selectedConnId, {
        credentialName: storeCredForm.credentialName.trim(),
        plaintextSecret: storeCredForm.plaintextSecret,
      });
      closeStoreCredModal();
      setFeedback({
        type: 'success',
        message: `Credential ${created.credentialName} v${created.secretVersion} vaulted (${created.maskedPreview}).`,
      });
      await loadCredentialsAndMappings(selectedConnId);
    } catch (err) {
      setFeedback({ type: 'error', message: err instanceof Error ? err.message : 'Failed to vault credential.' });
    } finally {
      setBusy(false);
    }
  };

  const handleRotateCredential = async (e: React.FormEvent) => {
    e.preventDefault();
    if (busy || !selectedConnId) return;
    setBusy(true);
    setFeedback(null);
    try {
      const rotated = await integrationsApi.rotateCredential(selectedConnId, {
        credentialName: rotateCredForm.credentialName.trim(),
        newPlaintextSecret: rotateCredForm.newPlaintextSecret,
        overlapWindowHours: Number(rotateCredForm.overlapWindowHours) || 24,
        reason: rotateCredForm.reason.trim() || null,
      });
      closeRotateCredModal();
      setFeedback({
        type: 'success',
        message: `Credential ${rotated.credentialName} rotated to v${rotated.secretVersion} (${rotated.maskedPreview}) with overlap window.`,
      });
      await loadCredentialsAndMappings(selectedConnId);
    } catch (err) {
      setFeedback({ type: 'error', message: err instanceof Error ? err.message : 'Failed to rotate credential.' });
    } finally {
      setBusy(false);
    }
  };

  const handleCreateMapping = async (e: React.FormEvent) => {
    e.preventDefault();
    if (busy || !selectedConnId) return;
    setBusy(true);
    setFeedback(null);
    try {
      const created = await integrationsApi.createMapping(selectedConnId, {
        namespace: Number(mapForm.namespace),
        internalEntityType: mapForm.internalEntityType.trim(),
        internalCode: mapForm.internalCode.trim(),
        externalCode: mapForm.externalCode.trim(),
        direction: Number(mapForm.direction),
        notes: mapForm.notes.trim() || null,
      });
      closeMapModal();
      setFeedback({
        type: 'success',
        message: `Mapping ${created.internalCode} -> ${created.externalCode} created.`,
      });
      await loadCredentialsAndMappings(selectedConnId);
    } catch (err) {
      setFeedback({ type: 'error', message: err instanceof Error ? err.message : 'Failed to create code mapping.' });
    } finally {
      setBusy(false);
    }
  };

  const openOutboxAudits = async (ev: IntegrationOutboxEventDto) => {
    setAuditModalEvent(ev);
    try {
      setOutboxAudits(await integrationsApi.getOutboxAuditLogs(ev.id));
    } catch {
      setOutboxAudits([]);
    }
  };

  const selectedConnection = connections.find((c) => c.id === selectedConnId) || null;
  const isSelectedConnRetired = selectedConnection ? labelOf(selectedConnection.status, STATUS_MAP) === 'Retired' : false;
  const visibleCategoryOptions = user?.userType === UserType.Client
    ? CATEGORY_OPTIONS.filter((opt) => !PLATFORM_CATEGORY_IDS.has(opt.value))
    : CATEGORY_OPTIONS;

  return (
    <PermissionGuard
      requiredPermissions={[
        'integrations:view',
        'integrations:manage',
        'integrations:credentials:view',
        'integrations:credentials:manage',
        'integrations:credentials:rotate',
        'integrations:outbox:view',
        'integrations:outbox:replay',
      ]}
    >
      <div className="outbound-page-container billing-workbench integration-hub-page" data-testid="integration-hub-admin">
        <div className="billing-card">
          <div className="billing-card-header" style={{ marginBottom: 0 }}>
            <div>
              <h2 className="billing-card-title">Integration Hub, Credential Vault &amp; Outbox DLQ</h2>
              <p className="billing-card-subtitle">
                Manage integration connections, D4 KMS vaulted credentials with zero-downtime rotation, external code mappings, and outbox/DLQ replay.
              </p>
            </div>
            <div style={{ display: 'flex', gap: '8px', flexWrap: 'wrap', alignItems: 'center' }}>
              <button type="button" className="btn btn-secondary" onClick={() => void loadConnectionsAndVault()} disabled={loading || busy}>
                Refresh
              </button>
            </div>
          </div>
        </div>

        {vaultHealth && (
          <div style={{ marginBottom: '16px' }}>
            <Alert
              tone={vaultHealth.isProductionCompliant ? 'success' : 'warning'}
              data-testid="vault-health-banner"
            >
              <strong>Vault Provider:</strong> {labelOf(vaultHealth.activeProvider, VAULT_PROVIDER_MAP)} ({vaultHealth.environmentName}) — {vaultHealth.statusMessage}
            </Alert>
          </div>
        )}

        {feedback && (
          <div style={{ marginBottom: '16px' }}>
            <BillingAlert tone={feedback.type} message={feedback.message} onDismiss={() => setFeedback(null)} />
          </div>
        )}

        <div className="billing-tabs" role="tablist" aria-label="Integration Hub Sections">
          <button type="button" role="tab" aria-selected={tab === 'connections'} className={`billing-tab-btn ${tab === 'connections' ? 'active' : ''}`} onClick={() => setTab('connections')} data-testid="tab-connections">
            Connections ({connections.length})
          </button>
          <button type="button" role="tab" aria-selected={tab === 'credentials'} className={`billing-tab-btn ${tab === 'credentials' ? 'active' : ''}`} onClick={() => setTab('credentials')} data-testid="tab-credentials">
            Credential Vault ({credentials.length})
          </button>
          <button type="button" role="tab" aria-selected={tab === 'mappings'} className={`billing-tab-btn ${tab === 'mappings' ? 'active' : ''}`} onClick={() => setTab('mappings')} data-testid="tab-mappings">
            Code Mappings ({mappings.length})
          </button>
          <button type="button" role="tab" aria-selected={tab === 'outbox'} className={`billing-tab-btn ${tab === 'outbox' ? 'active' : ''}`} onClick={() => setTab('outbox')} data-testid="tab-outbox">
            Outbox &amp; DLQ ({outboxMetrics?.deadLetteredCount ?? 0} DLQ)
          </button>
          <button type="button" role="tab" aria-selected={tab === 'connectors'} className={`billing-tab-btn ${tab === 'connectors' ? 'active' : ''}`} onClick={() => setTab('connectors')} data-testid="tab-connectors">
            Connectors ({connectorCatalog.length})
          </button>
        </div>

        {/* =============================================================== */}
        {/* TAB 5: MDM-5.2 EXTERNAL CONNECTORS CATALOG                      */}
        {/* =============================================================== */}
        {tab === 'connectors' && (
          <div className="outbound-card" data-testid="connectors-catalog-panel">
            <h2 style={{ margin: '0 0 8px' }}>External Integration Connectors</h2>
            <p className="text-muted" style={{ margin: '0 0 12px' }}>
              Registered provider contracts with explicit D2/D5 production approval gates. Production submissions fail closed unless live partner/statutory gates are enabled.
            </p>
            <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="External connectors table">
              <table className="data-table">
                <thead>
                  <tr>
                    <th>Connector</th>
                    <th>Category</th>
                    <th>Provider</th>
                    <th>Gate</th>
                    <th>Production Gate</th>
                    <th>Capabilities</th>
                    <th>Safeguards</th>
                  </tr>
                </thead>
                <tbody>
                  {connectorCatalog.length === 0 ? (
                    <tr><td colSpan={7}>No external connectors registered for your scope.</td></tr>
                  ) : connectorCatalog.map((c) => (
                    <tr key={`${c.category}-${c.providerCode}`}>
                      <td><strong>{c.displayName}</strong></td>
                      <td>{labelOf(c.category, CAT_MAP)}</td>
                      <td className="mono-cell">{c.providerCode}</td>
                      <td className="mono-cell">{c.gateCode}</td>
                      <td>
                        <BillingStatusBadge status={c.isLiveProductionGateEnabled ? 'Active' : 'Suspended'} />
                      </td>
                      <td>
                        {[c.supportsOutboundDispatch ? 'Outbound' : null, c.supportsInboundPolling ? 'Inbound Poll' : null].filter(Boolean).join(', ')}
                      </td>
                      <td style={{ maxWidth: '320px', fontSize: '12px' }}>{c.safeguardSummary}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        )}

        {/* =============================================================== */}
        {/* TAB 1: CONNECTIONS                                               */}
        {/* =============================================================== */}
        {tab === 'connections' && (
          <div className="outbound-card">
            <div style={{ display: 'flex', justifyContent: 'space-between', flexWrap: 'wrap', gap: '8px', marginBottom: '12px' }}>
              <h2 style={{ margin: 0 }}>Integration Connections</h2>
              {canManageConnections && (
                <button
                  type="button"
                  className="btn btn-primary"
                  onClick={() => {
                    setEditingConn(null);
                    setConnForm({
                      connectionCode: '',
                      name: '',
                      category: 5,
                      providerCode: '',
                      environment: 1,
                      authType: 1,
                      countryCode: activeFacility?.countryCode || '',
                      baseEndpointUrl: '',
                      timeoutSeconds: '30',
                      maxRetryAttempts: '5',
                      baseBackoffSeconds: '30',
                      notes: '',
                    });
                    setConnModalOpen(true);
                  }}
                  data-testid="new-connection-btn"
                >
                  New Connection
                </button>
              )}
            </div>

            {loading ? (
              <p>Loading integration connections...</p>
            ) : connections.length === 0 ? (
              <div className="empty-inline-state">No integration connections configured for this scope.</div>
            ) : (
              <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Integration connections table">
                <table className="data-table">
                  <thead>
                    <tr>
                      <th>Code</th>
                      <th>Name</th>
                      <th>Category</th>
                      <th>Provider</th>
                      <th>Env</th>
                      <th>Status</th>
                      <th>Rev</th>
                      <th>Actions</th>
                    </tr>
                  </thead>
                  <tbody>
                    {connections.map((c) => {
                      const statusLabel = labelOf(c.status, STATUS_MAP);
                      return (
                        <tr key={c.id}>
                          <td className="mono-cell">{c.connectionCode}</td>
                          <td>{c.name}</td>
                          <td>{labelOf(c.category, CAT_MAP)}</td>
                          <td className="mono-cell">{c.providerCode}</td>
                          <td>{labelOf(c.environment, ENV_MAP)}</td>
                          <td><BillingStatusBadge status={statusLabel} /></td>
                          <td>v{c.configRevision}</td>
                          <td style={{ display: 'flex', gap: '6px', flexWrap: 'wrap' }}>
                            <button
                              type="button"
                              className="btn btn-sm btn-secondary"
                              onClick={() => { setSelectedConnId(c.id); setTab('credentials'); }}
                            >
                              Vault
                            </button>
                            {canManageConnections && statusLabel !== 'Retired' && (
                              <>
                                <button
                                  type="button"
                                  className="btn btn-sm btn-secondary"
                                  onClick={() => {
                                    setEditingConn(c);
                                    setConnForm({
                                      connectionCode: c.connectionCode,
                                      name: c.name,
                                      category: typeof c.category === 'number' ? c.category : 5,
                                      providerCode: c.providerCode,
                                      environment: typeof c.environment === 'number' ? c.environment : 1,
                                      authType: typeof c.authType === 'number' ? c.authType : 1,
                                      countryCode: c.countryCode || '',
                                      baseEndpointUrl: c.baseEndpointUrl || '',
                                      timeoutSeconds: String(c.timeoutSeconds),
                                      maxRetryAttempts: String(c.maxRetryAttempts),
                                      baseBackoffSeconds: String(c.baseBackoffSeconds),
                                      notes: c.notes || '',
                                    });
                                    setConnModalOpen(true);
                                  }}
                                >
                                  Edit
                                </button>
                                {statusLabel !== 'Active' && (
                                  <button
                                    type="button"
                                    className="btn btn-sm btn-primary"
                                    disabled={busy}
                                    onClick={async () => {
                                      setBusy(true);
                                      try {
                                        await integrationsApi.activateConnection(c.id);
                                        setFeedback({ type: 'success', message: `Connection ${c.connectionCode} activated.` });
                                        await loadConnectionsAndVault();
                                      } catch (err) {
                                        setFeedback({ type: 'error', message: err instanceof Error ? err.message : 'Activation failed.' });
                                      } finally {
                                        setBusy(false);
                                      }
                                    }}
                                  >
                                    Activate
                                  </button>
                                )}
                                {statusLabel === 'Active' && (
                                  <button
                                    type="button"
                                    className="btn btn-sm btn-secondary"
                                    disabled={busy}
                                    onClick={async () => {
                                      setBusy(true);
                                      try {
                                        await integrationsApi.suspendConnection(c.id, 'Suspended by administrator');
                                        setFeedback({ type: 'warning', message: `Connection ${c.connectionCode} suspended.` });
                                        await loadConnectionsAndVault();
                                      } catch (err) {
                                        setFeedback({ type: 'error', message: err instanceof Error ? err.message : 'Suspend failed.' });
                                      } finally {
                                        setBusy(false);
                                      }
                                    }}
                                  >
                                    Suspend
                                  </button>
                                )}
                                <button
                                  type="button"
                                  className="btn btn-sm btn-danger"
                                  disabled={busy}
                                  onClick={() =>
                                    setConfirmState({
                                      isOpen: true,
                                      title: `Retire Connection ${c.connectionCode}`,
                                      subtitle: 'Terminal lifecycle transition',
                                      description: `Retiring ${c.connectionCode} permanently blocks future credential rotation, code mapping changes, and outbox enqueueing.`,
                                      confirmLabel: 'Retire Connection',
                                      confirmTone: 'danger',
                                      requireReason: true,
                                      boundContextKey: `retire-conn:${c.id}:${c.configRevision}`,
                                      onExecute: async (reason) => {
                                        await integrationsApi.retireConnection(c.id, reason);
                                        setFeedback({ type: 'warning', message: `Connection ${c.connectionCode} retired.` });
                                        await loadConnectionsAndVault();
                                      },
                                    })
                                  }
                                >
                                  Retire
                                </button>
                              </>
                            )}
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        )}

        {/* =============================================================== */}
        {/* TAB 2: CREDENTIAL VAULT (D4)                                    */}
        {/* =============================================================== */}
        {tab === 'credentials' && (
          <div className="outbound-card">
            <div style={{ display: 'flex', justifyContent: 'space-between', flexWrap: 'wrap', gap: '12px', marginBottom: '12px', alignItems: 'center' }}>
              <div style={{ display: 'flex', gap: '8px', alignItems: 'center', flexWrap: 'wrap' }}>
                <label htmlFor="vault-conn-select" style={{ fontWeight: 600 }}>Connection:</label>
                <select
                  id="vault-conn-select"
                  className="form-select"
                  value={selectedConnId}
                  onChange={(e) => setSelectedConnId(e.target.value)}
                >
                  <option value="">Select connection...</option>
                  {connections.map((c) => (
                    <option key={c.id} value={c.id}>{c.connectionCode} — {c.name}</option>
                  ))}
                </select>
              </div>
              <div style={{ display: 'flex', gap: '8px', flexWrap: 'wrap' }}>
                {canManageCreds && selectedConnection && !isSelectedConnRetired && (
                  <button type="button" className="btn btn-primary" disabled={busy} onClick={() => setStoreCredOpen(true)} data-testid="store-credential-btn">
                    Store Credential
                  </button>
                )}
                {canRotateCreds && selectedConnection && !isSelectedConnRetired && (
                  <button type="button" className="btn btn-secondary" disabled={busy} onClick={() => setRotateCredOpen(true)} data-testid="rotate-credential-btn">
                    Rotate Credential
                  </button>
                )}
              </div>
            </div>

            {!selectedConnection ? (
              <div className="empty-inline-state">Select an integration connection to inspect its vaulted credentials.</div>
            ) : (
              <>
                <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Vaulted credentials table" style={{ marginBottom: '20px' }}>
                  <table className="data-table">
                    <thead>
                      <tr>
                        <th>Name</th>
                        <th>Slot</th>
                        <th>Version</th>
                        <th>Masked Preview</th>
                        <th>Provider</th>
                        <th>Status</th>
                        <th>Actions</th>
                      </tr>
                    </thead>
                    <tbody>
                      {credentials.length === 0 ? (
                        <tr><td colSpan={7}>No credentials vaulted for this connection.</td></tr>
                      ) : credentials.map((cred) => {
                        const slotLabel = labelOf(cred.slot, SLOT_MAP);
                        const stLabel = labelOf(cred.status, CRED_STATUS_MAP);
                        return (
                          <tr key={cred.id}>
                            <td className="mono-cell">{cred.credentialName}</td>
                            <td><BillingStatusBadge status={slotLabel} /></td>
                            <td>v{cred.secretVersion}</td>
                            <td className="mono-cell">{cred.maskedPreview}</td>
                            <td>{labelOf(cred.vaultProvider, VAULT_PROVIDER_MAP)}</td>
                            <td><BillingStatusBadge status={stLabel} /></td>
                            <td style={{ display: 'flex', gap: '6px', flexWrap: 'wrap' }}>
                              {canRotateCreds && !isSelectedConnRetired && slotLabel === 'Secondary' && stLabel === 'RotatingOverlap' && (
                                <button
                                  type="button"
                                  className="btn btn-sm btn-secondary"
                                  disabled={busy}
                                  onClick={() =>
                                    setConfirmState({
                                      isOpen: true,
                                      title: `Promote ${cred.credentialName} v${cred.secretVersion} to Primary`,
                                      subtitle: 'Credential slot promotion',
                                      description: `Promoting ${cred.credentialName} v${cred.secretVersion} (${cred.maskedPreview}) demotes the current Primary into overlap.`,
                                      confirmLabel: 'Promote to Primary',
                                      confirmTone: 'primary',
                                      requireReason: false,
                                      boundContextKey: `promote-cred:${cred.id}:${cred.configRevision}`,
                                      onExecute: async () => {
                                        await integrationsApi.promoteCredential(selectedConnection.id, cred.id);
                                        setFeedback({ type: 'success', message: `Promoted ${cred.credentialName} v${cred.secretVersion} to Primary.` });
                                        await loadCredentialsAndMappings(selectedConnection.id);
                                      },
                                    })
                                  }
                                >
                                  Promote
                                </button>
                              )}
                              {canRotateCreds && stLabel !== 'Revoked' && (
                                <button
                                  type="button"
                                  className="btn btn-sm btn-danger"
                                  disabled={busy}
                                  onClick={() =>
                                    setConfirmState({
                                      isOpen: true,
                                      title: `Revoke ${cred.credentialName} v${cred.secretVersion}`,
                                      subtitle: 'Immediate secret revocation',
                                      description: `Revoking ${cred.credentialName} v${cred.secretVersion} (${cred.maskedPreview}) immediately invalidates it in the vault and logs an immutable audit entry.`,
                                      confirmLabel: 'Revoke Secret',
                                      confirmTone: 'danger',
                                      requireReason: true,
                                      boundContextKey: `revoke-cred:${cred.id}:${cred.configRevision}`,
                                      onExecute: async (reason) => {
                                        await integrationsApi.revokeCredential(selectedConnection.id, cred.id, reason);
                                        setFeedback({ type: 'warning', message: `Credential ${cred.credentialName} v${cred.secretVersion} revoked.` });
                                        await loadCredentialsAndMappings(selectedConnection.id);
                                      },
                                    })
                                  }
                                >
                                  Revoke
                                </button>
                              )}
                            </td>
                          </tr>
                        );
                      })}
                    </tbody>
                  </table>
                </div>

                <h3>Immutable Secret Access Audit Trail</h3>
                <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Secret access audit trail table">
                  <table className="data-table">
                    <thead>
                      <tr>
                        <th>Action</th>
                        <th>Version</th>
                        <th>Outcome</th>
                        <th>Details</th>
                        <th>Timestamp (UTC)</th>
                      </tr>
                    </thead>
                    <tbody>
                      {secretAudits.length === 0 ? (
                        <tr><td colSpan={5}>No secret access audit logs recorded yet.</td></tr>
                      ) : secretAudits.map((a) => (
                        <tr key={a.id}>
                          <td>{String(a.action)}</td>
                          <td>{a.secretVersion ? `v${a.secretVersion}` : '—'}</td>
                          <td><BillingStatusBadge status={a.outcome} /></td>
                          <td>{a.details || '—'}</td>
                          <td className="mono-cell">{new Date(a.occurredAtUtc).toISOString()}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              </>
            )}
          </div>
        )}

        {/* =============================================================== */}
        {/* TAB 3: EXTERNAL CODE MAPPINGS                                   */}
        {/* =============================================================== */}
        {tab === 'mappings' && (
          <div className="outbound-card">
            <div style={{ display: 'flex', justifyContent: 'space-between', flexWrap: 'wrap', gap: '12px', marginBottom: '12px', alignItems: 'center' }}>
              <div style={{ display: 'flex', gap: '8px', alignItems: 'center', flexWrap: 'wrap' }}>
                <label htmlFor="map-conn-select" style={{ fontWeight: 600 }}>Connection:</label>
                <select
                  id="map-conn-select"
                  className="form-select"
                  value={selectedConnId}
                  onChange={(e) => setSelectedConnId(e.target.value)}
                >
                  <option value="">Select connection...</option>
                  {connections.map((c) => (
                    <option key={c.id} value={c.id}>{c.connectionCode} — {c.name}</option>
                  ))}
                </select>
              </div>
              {canManageConnections && selectedConnection && (
                <button type="button" className="btn btn-primary" onClick={() => setMapModalOpen(true)} data-testid="new-mapping-btn">
                  New Code Mapping
                </button>
              )}
            </div>

            {!selectedConnection ? (
              <div className="empty-inline-state">Select a connection to manage its external code mappings.</div>
            ) : (
              <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="External code mappings table">
                <table className="data-table">
                  <thead>
                    <tr>
                      <th>Namespace</th>
                      <th>Entity</th>
                      <th>Internal Code</th>
                      <th>External Code</th>
                      <th>Direction</th>
                      <th>Status</th>
                      <th>Actions</th>
                    </tr>
                  </thead>
                  <tbody>
                    {mappings.length === 0 ? (
                      <tr><td colSpan={7}>No external code mappings configured for this connection.</td></tr>
                    ) : mappings.map((m) => {
                      const stLabel = labelOf(m.status, MAP_STATUS_MAP);
                      return (
                        <tr key={m.id}>
                          <td>{labelOf(m.namespace, NS_MAP)}</td>
                          <td>{m.internalEntityType}</td>
                          <td className="mono-cell">{m.internalCode}</td>
                          <td className="mono-cell">{m.externalCode}</td>
                          <td>{labelOf(m.direction, DIR_MAP)}</td>
                          <td><BillingStatusBadge status={stLabel} /></td>
                          <td style={{ display: 'flex', gap: '6px' }}>
                            {canManageConnections && stLabel === 'Active' && (
                              <button
                                type="button"
                                className="btn btn-sm btn-secondary"
                                disabled={busy}
                                onClick={async () => {
                                  setBusy(true);
                                  try {
                                    await integrationsApi.setMappingStatus(selectedConnection.id, m.id, 2, 'Deactivated');
                                    setFeedback({ type: 'warning', message: `Mapping ${m.internalCode} deactivated.` });
                                    await loadCredentialsAndMappings(selectedConnection.id);
                                  } catch (err) {
                                    setFeedback({ type: 'error', message: err instanceof Error ? err.message : 'Status update failed.' });
                                  } finally {
                                    setBusy(false);
                                  }
                                }}
                              >
                                Deactivate
                              </button>
                            )}
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        )}

        {/* =============================================================== */}
        {/* TAB 4: OUTBOX & DLQ                                             */}
        {/* =============================================================== */}
        {tab === 'outbox' && (
          <div className="outbound-card">
            {outboxMetrics && (
              <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(130px, 1fr))', gap: '10px', marginBottom: '16px' }} data-testid="outbox-metrics-grid">
                <div className="kpi-mini-card"><span>Pending</span><strong>{outboxMetrics.pendingCount}</strong></div>
                <div className="kpi-mini-card"><span>Retryable</span><strong>{outboxMetrics.failedRetryableCount}</strong></div>
                <div className="kpi-mini-card"><span>Dead-Lettered</span><strong>{outboxMetrics.deadLetteredCount}</strong></div>
                <div className="kpi-mini-card"><span>Succeeded</span><strong>{outboxMetrics.succeededCount}</strong></div>
                <div className="kpi-mini-card"><span>Retries</span><strong>{outboxMetrics.totalRetriesObserved}</strong></div>
              </div>
            )}

            <div style={{ display: 'flex', justifyContent: 'space-between', flexWrap: 'wrap', gap: '12px', marginBottom: '12px', alignItems: 'center' }}>
              <div style={{ display: 'flex', gap: '8px', flexWrap: 'wrap', alignItems: 'center' }}>
                <select
                  aria-label="Filter Outbox Status"
                  className="form-select"
                  value={outboxStatusFilter}
                  onChange={(e) => setOutboxStatusFilter(e.target.value)}
                >
                  <option value="">All Statuses</option>
                  <option value="Pending">Pending</option>
                  <option value="Processing">Processing</option>
                  <option value="FailedRetryable">FailedRetryable</option>
                  <option value="DeadLettered">DeadLettered</option>
                  <option value="Succeeded">Succeeded</option>
                  <option value="Cancelled">Cancelled</option>
                </select>
                <button type="button" className="btn btn-secondary" onClick={() => void loadOutbox()} disabled={busy}>
                  Refresh Outbox
                </button>
              </div>
              {isStaff && canReplayOutbox && (isSuperAdmin || Boolean(selectedConnId)) && (
                <button
                  type="button"
                  className="btn btn-primary"
                  disabled={busy}
                  data-testid="process-outbox-batch-btn"
                  onClick={async () => {
                    setBusy(true);
                    try {
                      const sweep = await integrationsApi.processOutboxBatch(20, isSuperAdmin ? undefined : selectedConnId);
                      setFeedback({
                        type: 'success',
                        message: `Sweep processed ${sweep.claimedCount} event(s): ${sweep.succeededCount} succeeded, ${sweep.retryScheduledCount} retryable, ${sweep.deadLetteredCount} dead-lettered.`,
                      });
                      await loadOutbox();
                    } catch (err) {
                      setFeedback({ type: 'error', message: err instanceof Error ? err.message : 'Outbox sweep failed.' });
                    } finally {
                      setBusy(false);
                    }
                  }}
                >
                  Process Pending Batch
                </button>
              )}
            </div>

            <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Outbox and DLQ events table">
              <table className="data-table">
                <thead>
                  <tr>
                    <th>Event Key</th>
                    <th>Type</th>
                    <th>Status</th>
                    <th>Attempts</th>
                    <th>Replays</th>
                    <th>Last Error</th>
                    <th>Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {outboxEvents.length === 0 ? (
                    <tr><td colSpan={7}>No outbox events match the current filter.</td></tr>
                  ) : outboxEvents.map((ev) => {
                    const stLabel = labelOf(ev.status, OUTBOX_STATUS_MAP);
                    return (
                      <tr key={ev.id} data-testid={`outbox-row-${ev.eventKey}`}>
                        <td className="mono-cell">{ev.eventKey}</td>
                        <td>{ev.eventType}</td>
                        <td><BillingStatusBadge status={stLabel} /></td>
                        <td>{ev.attemptCount}/{ev.maxAttempts}</td>
                        <td>{ev.replayCount}</td>
                        <td>{ev.lastErrorCode ? `${ev.lastErrorCode}: ${ev.lastErrorMessage || ''}` : '—'}</td>
                        <td style={{ display: 'flex', gap: '6px', flexWrap: 'wrap' }}>
                          <button type="button" className="btn btn-sm btn-secondary" onClick={() => void openOutboxAudits(ev)}>
                            History
                          </button>
                          {canReplayOutbox && (stLabel === 'DeadLettered' || stLabel === 'FailedRetryable') && (
                            <button
                              type="button"
                              className="btn btn-sm btn-primary"
                              disabled={busy}
                              data-testid={`replay-outbox-btn-${ev.eventKey}`}
                              onClick={() =>
                                setConfirmState({
                                  isOpen: true,
                                  title: `Replay Outbox Event ${ev.eventKey}`,
                                  subtitle: `Current status: ${stLabel}`,
                                  description: `Requeue event ${ev.eventKey} (${ev.eventType}) from ${stLabel} to Pending with a fresh idempotent replay key.`,
                                  confirmLabel: 'Confirm Replay',
                                  confirmTone: 'primary',
                                  requireReason: true,
                                  boundContextKey: `replay-outbox:${ev.id}:${ev.configRevision}`,
                                  onExecute: async (reason) => {
                                    await integrationsApi.replayOutboxEvent(ev.id, {
                                      replayIdempotencyKey: `replay-${ev.id}-${Date.now()}`,
                                      additionalAttempts: 3,
                                      reason,
                                    });
                                    setFeedback({ type: 'success', message: `Event ${ev.eventKey} replayed to Pending.` });
                                    await loadOutbox();
                                  },
                                })
                              }
                            >
                              Replay
                            </button>
                          )}
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          </div>
        )}

        {/* =============================================================== */}
        {/* MODALS                                                          */}
        {/* =============================================================== */}
        <Modal isOpen={connModalOpen} onClose={closeConnModal} title={editingConn ? `Edit Connection ${editingConn.connectionCode}` : 'New Integration Connection'}>
          <form onSubmit={handleSaveConnection} className="outbound-form-stack">
            {!editingConn && (
              <div className="form-field-group">
                <label className="field-label" htmlFor="conn-code">Connection Code *</label>
                <input id="conn-code" className="form-input" required value={connForm.connectionCode} onChange={(e) => { const v = e.target.value; setConnForm((p) => ({ ...p, connectionCode: v })); }} />
              </div>
            )}
            <div className="form-field-group">
              <label className="field-label" htmlFor="conn-name">Name *</label>
              <input id="conn-name" className="form-input" required value={connForm.name} onChange={(e) => { const v = e.target.value; setConnForm((p) => ({ ...p, name: v })); }} />
            </div>
            <div className="billing-grid-2">
              {!editingConn && (
                <div className="form-field-group">
                  <label className="field-label" htmlFor="conn-category">Category</label>
                  <select id="conn-category" className="form-select" value={connForm.category} onChange={(e) => { const v = Number(e.target.value); setConnForm((p) => ({ ...p, category: v })); }}>
                    {visibleCategoryOptions.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
                  </select>
                </div>
              )}
              <div className="form-field-group">
                <label className="field-label" htmlFor="conn-provider">Provider Code *</label>
                <input id="conn-provider" className="form-input" required value={connForm.providerCode} onChange={(e) => { const v = e.target.value; setConnForm((p) => ({ ...p, providerCode: v })); }} />
              </div>
              {!editingConn && (
                <div className="form-field-group">
                  <label className="field-label" htmlFor="conn-env">Environment</label>
                  <select id="conn-env" className="form-select" value={connForm.environment} onChange={(e) => { const v = Number(e.target.value); setConnForm((p) => ({ ...p, environment: v })); }}>
                    {ENV_OPTIONS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
                  </select>
                </div>
              )}
              <div className="form-field-group">
                <label className="field-label" htmlFor="conn-auth">Auth Type</label>
                <select id="conn-auth" className="form-select" value={connForm.authType} onChange={(e) => { const v = Number(e.target.value); setConnForm((p) => ({ ...p, authType: v })); }}>
                  {AUTH_TYPE_OPTIONS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
                </select>
              </div>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="conn-endpoint">Base Endpoint URL (Optional)</label>
              <input id="conn-endpoint" className="form-input" placeholder="https://sandbox.example.test/api" value={connForm.baseEndpointUrl} onChange={(e) => { const v = e.target.value; setConnForm((p) => ({ ...p, baseEndpointUrl: v })); }} />
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={closeConnModal}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>{editingConn ? 'Save Connection' : 'Create Connection'}</button>
            </div>
          </form>
        </Modal>

        <Modal isOpen={storeCredOpen} onClose={closeStoreCredModal} title="Store Vaulted Credential">
          <form onSubmit={handleStoreCredential} className="outbound-form-stack">
            <div className="form-field-group">
              <label className="field-label" htmlFor="cred-name">Credential Name *</label>
              <input id="cred-name" className="form-input" required value={storeCredForm.credentialName} onChange={(e) => { const v = e.target.value; setStoreCredForm((p) => ({ ...p, credentialName: v })); }} />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="cred-secret">Secret Value (min 8 chars, never displayed again) *</label>
              <input id="cred-secret" type="password" autoComplete="new-password" className="form-input" required minLength={8} value={storeCredForm.plaintextSecret} onChange={(e) => { const v = e.target.value; setStoreCredForm((p) => ({ ...p, plaintextSecret: v })); }} />
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={closeStoreCredModal}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>Vault Secret</button>
            </div>
          </form>
        </Modal>

        <Modal isOpen={rotateCredOpen} onClose={closeRotateCredModal} title="Rotate Credential (Zero-Downtime Overlap)">
          <form onSubmit={handleRotateCredential} className="outbound-form-stack">
            <div className="form-field-group">
              <label className="field-label" htmlFor="rot-name">Credential Name *</label>
              <input id="rot-name" className="form-input" required value={rotateCredForm.credentialName} onChange={(e) => { const v = e.target.value; setRotateCredForm((p) => ({ ...p, credentialName: v })); }} />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="rot-secret">New Secret Value (min 8 chars) *</label>
              <input id="rot-secret" type="password" autoComplete="new-password" className="form-input" required minLength={8} value={rotateCredForm.newPlaintextSecret} onChange={(e) => { const v = e.target.value; setRotateCredForm((p) => ({ ...p, newPlaintextSecret: v })); }} />
            </div>
            <div className="billing-grid-2">
              <div className="form-field-group">
                <label className="field-label" htmlFor="rot-overlap">Overlap Window (Hours)</label>
                <input id="rot-overlap" type="number" min={0} max={168} className="form-input" value={rotateCredForm.overlapWindowHours} onChange={(e) => { const v = e.target.value; setRotateCredForm((p) => ({ ...p, overlapWindowHours: v })); }} />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="rot-reason">Audit Reason</label>
                <input id="rot-reason" className="form-input" value={rotateCredForm.reason} onChange={(e) => { const v = e.target.value; setRotateCredForm((p) => ({ ...p, reason: v })); }} />
              </div>
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={closeRotateCredModal}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>Rotate Secret</button>
            </div>
          </form>
        </Modal>

        <Modal isOpen={mapModalOpen} onClose={closeMapModal} title="New External Code Mapping">
          <form onSubmit={handleCreateMapping} className="outbound-form-stack">
            <div className="billing-grid-2">
              <div className="form-field-group">
                <label className="field-label" htmlFor="map-ns">Namespace</label>
                <select id="map-ns" className="form-select" value={mapForm.namespace} onChange={(e) => { const v = Number(e.target.value); setMapForm((p) => ({ ...p, namespace: v })); }}>
                  {NAMESPACE_OPTIONS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
                </select>
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="map-dir">Direction</label>
                <select id="map-dir" className="form-select" value={mapForm.direction} onChange={(e) => { const v = Number(e.target.value); setMapForm((p) => ({ ...p, direction: v })); }}>
                  {DIRECTION_OPTIONS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
                </select>
              </div>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="map-entity">Internal Entity Type *</label>
              <input id="map-entity" className="form-input" required value={mapForm.internalEntityType} onChange={(e) => { const v = e.target.value; setMapForm((p) => ({ ...p, internalEntityType: v })); }} />
            </div>
            <div className="billing-grid-2">
              <div className="form-field-group">
                <label className="field-label" htmlFor="map-internal">Internal Code *</label>
                <input id="map-internal" className="form-input" required value={mapForm.internalCode} onChange={(e) => { const v = e.target.value; setMapForm((p) => ({ ...p, internalCode: v })); }} />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="map-external">External Code *</label>
                <input id="map-external" className="form-input" required value={mapForm.externalCode} onChange={(e) => { const v = e.target.value; setMapForm((p) => ({ ...p, externalCode: v })); }} />
              </div>
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={closeMapModal}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>Create Mapping</button>
            </div>
          </form>
        </Modal>

        <Modal isOpen={Boolean(auditModalEvent)} onClose={closeAuditModal} title={`Outbox Processing History — ${auditModalEvent?.eventKey || ''}`}>
          <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Outbox audit trail table">
            <table className="data-table">
              <thead>
                <tr>
                  <th>Action</th>
                  <th>Attempt</th>
                  <th>Error Code</th>
                  <th>Details</th>
                  <th>Occurred (UTC)</th>
                </tr>
              </thead>
              <tbody>
                {outboxAudits.length === 0 ? (
                  <tr><td colSpan={5}>No audit entries found.</td></tr>
                ) : outboxAudits.map((a) => (
                  <tr key={a.id}>
                    <td>{String(a.action)}</td>
                    <td>{a.attemptNumber}</td>
                    <td className="mono-cell">{a.errorCode || '—'}</td>
                    <td>{a.details || '—'}</td>
                    <td className="mono-cell">{new Date(a.occurredAtUtc).toISOString()}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </Modal>

        {confirmState && (
          <ConfirmActionModal
            isOpen={confirmState.isOpen}
            title={confirmState.title}
            subtitle={confirmState.subtitle}
            description={confirmState.description}
            confirmLabel={confirmState.confirmLabel}
            confirmTone={confirmState.confirmTone}
            requireReason={confirmState.requireReason}
            isBusy={busy}
            boundContextKey={confirmState.boundContextKey}
            onCancel={closeConfirm}
            onConfirm={async (reason) => {
              setBusy(true);
              try {
                await confirmState.onExecute(reason);
                closeConfirm();
              } catch (err) {
                setFeedback({ type: 'error', message: err instanceof Error ? err.message : 'Action failed.' });
              } finally {
                setBusy(false);
              }
            }}
          />
        )}
      </div>
    </PermissionGuard>
  );
};
