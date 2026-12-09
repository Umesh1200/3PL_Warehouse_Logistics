import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { RouterProvider } from '../context/RouterContext';
import { IntegrationHubAdminPage } from '../pages/admin/IntegrationHubAdminPage';
import { integrationsApi } from '../services/integrationsApi';
import { UserType } from '../types/auth';

const mockUseAuth = vi.fn();
const mockUseFacility = vi.fn();

vi.mock('../context/AuthContext', () => ({
  useAuth: () => mockUseAuth(),
}));

vi.mock('../context/FacilityContext', () => ({
  useFacility: () => mockUseFacility(),
}));

vi.mock('../services/integrationsApi', () => ({
  integrationsApi: {
    getVaultStatus: vi.fn(),
    listConnections: vi.fn(),
    createConnection: vi.fn(),
    updateConnection: vi.fn(),
    activateConnection: vi.fn(),
    suspendConnection: vi.fn(),
    retireConnection: vi.fn(),
    listCredentials: vi.fn(),
    storeCredential: vi.fn(),
    rotateCredential: vi.fn(),
    promoteCredential: vi.fn(),
    revokeCredential: vi.fn(),
    listSecretAuditLogs: vi.fn(),
    listMappings: vi.fn(),
    createMapping: vi.fn(),
    setMappingStatus: vi.fn(),
    listOutboxEvents: vi.fn(),
    getOutboxMetrics: vi.fn(),
    getOutboxAuditLogs: vi.fn(),
    processOutboxBatch: vi.fn(),
    replayOutboxEvent: vi.fn(),
    getConnectorCatalog: vi.fn(),
  },
}));

describe('MDM-5.1 IntegrationHubAdminPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockUseFacility.mockReturnValue({ activeFacility: { id: 'fac-1', countryCode: 'US' } });
    vi.mocked(integrationsApi.getVaultStatus).mockResolvedValue({
      activeProvider: 'LocalEncryptedDev',
      environmentName: 'Development',
      isProductionCompliant: false,
      isExternalKmsConfigured: false,
      statusMessage: 'Development-only AES-256-GCM local vault active.',
    });
    vi.mocked(integrationsApi.listConnections).mockResolvedValue([
      {
        id: 'conn-1',
        connectionCode: 'ERP-SAP-1',
        name: 'SAP Sandbox',
        category: 'Erp',
        providerCode: 'SAP',
        environment: 'Sandbox',
        authType: 'ApiKey',
        timeoutSeconds: 30,
        maxRetryAttempts: 5,
        baseBackoffSeconds: 30,
        status: 'Active',
        isActive: true,
        configRevision: 2,
        createdAt: '2026-12-08T00:00:00Z',
      },
    ]);
    vi.mocked(integrationsApi.listCredentials).mockResolvedValue([
      {
        id: 'cred-1',
        integrationConnectionId: 'conn-1',
        credentialName: 'API_KEY',
        slot: 'Primary',
        secretVersion: 1,
        vaultProvider: 'LocalEncryptedDev',
        opaqueSecretReference: 'vault://local-dev/ERP-SAP-1/API_KEY/v1',
        maskedPreview: '****9999',
        status: 'Active',
        activatedAtUtc: '2026-12-08T00:00:00Z',
        configRevision: 1,
      },
    ]);
    vi.mocked(integrationsApi.listSecretAuditLogs).mockResolvedValue([]);
    vi.mocked(integrationsApi.listMappings).mockResolvedValue([]);
    vi.mocked(integrationsApi.listOutboxEvents).mockResolvedValue([
      {
        id: 'evt-1',
        integrationConnectionId: 'conn-1',
        connectionCode: 'ERP-SAP-1',
        eventKey: 'EVT-DLQ-1',
        idempotencyKey: 'idemp-dlq-1',
        eventType: 'OrderExported',
        payloadVersion: 1,
        payloadHashSha256: 'abc123',
        status: 'DeadLettered',
        attemptCount: 3,
        maxAttempts: 3,
        nextAttemptAtUtc: '2026-12-08T00:00:00Z',
        lastErrorCode: 'SIMULATED_PERMANENT_SCHEMA_ERROR',
        lastErrorMessage: 'Simulated permanent failure',
        replayCount: 0,
        configRevision: 2,
        createdAt: '2026-12-08T00:00:00Z',
      },
    ]);
    vi.mocked(integrationsApi.getOutboxMetrics).mockResolvedValue({
      pendingCount: 0,
      processingCount: 0,
      failedRetryableCount: 0,
      deadLetteredCount: 1,
      succeededCount: 2,
      cancelledCount: 0,
      oldestPendingLagSeconds: 0,
      totalRetriesObserved: 2,
    });
    vi.mocked(integrationsApi.getConnectorCatalog).mockResolvedValue([
      {
        category: 'StatutoryCbms',
        providerCode: 'IRD-NP',
        displayName: 'Nepal IRD CBMS Statutory Billing Connector',
        gateCode: 'D2-IRD-CBMS',
        isLiveProductionGateEnabled: false,
        supportsOutboundDispatch: true,
        supportsInboundPolling: false,
        safeguardSummary: 'Requires ReadyForDispatch and D2 gate.',
      },
    ]);
  });

  it('blocks Driver users with 403 Forbidden and makes zero API calls', () => {
    mockUseAuth.mockReturnValue({
      user: { id: 'drv-1', userType: UserType.Driver },
      isSuperAdmin: false,
      hasPermission: () => false,
      hasAnyPermission: () => false,
    });

    render(
      <RouterProvider>
        <IntegrationHubAdminPage />
      </RouterProvider>,
    );

    expect(screen.getByTestId('integrations-forbidden')).toBeTruthy();
    expect(integrationsApi.listConnections).not.toHaveBeenCalled();
  });

  it('renders connections, masked credentials, and executes confirmed DLQ replay', async () => {
    mockUseAuth.mockReturnValue({
      user: { id: 'staff-1', userType: UserType.Staff },
      isSuperAdmin: true,
      hasPermission: () => true,
      hasAnyPermission: () => true,
    });
    vi.mocked(integrationsApi.replayOutboxEvent).mockResolvedValue({
      id: 'evt-1',
      integrationConnectionId: 'conn-1',
      eventKey: 'EVT-DLQ-1',
      idempotencyKey: 'idemp-dlq-1',
      eventType: 'OrderExported',
      payloadVersion: 1,
      payloadHashSha256: 'abc123',
      status: 'Pending',
      attemptCount: 3,
      maxAttempts: 6,
      nextAttemptAtUtc: '2026-12-08T00:01:00Z',
      replayCount: 1,
      configRevision: 3,
      createdAt: '2026-12-08T00:00:00Z',
    });

    render(
      <RouterProvider>
        <IntegrationHubAdminPage />
      </RouterProvider>,
    );

    expect(await screen.findByText('ERP-SAP-1')).toBeTruthy();
    expect(screen.getByTestId('vault-health-banner')).toBeTruthy();

    fireEvent.click(screen.getByTestId('tab-credentials'));
    expect(await screen.findByText('****9999')).toBeTruthy();

    fireEvent.click(screen.getByTestId('tab-outbox'));
    expect(await screen.findByTestId('outbox-row-EVT-DLQ-1')).toBeTruthy();

    fireEvent.click(screen.getByTestId('replay-outbox-btn-EVT-DLQ-1'));
    const reasonBox = await screen.findByRole('textbox');
    fireEvent.change(reasonBox, { target: { value: 'Schema fixed upstream' } });
    fireEvent.click(screen.getByRole('button', { name: 'Confirm Replay' }));

    await waitFor(() => {
      expect(integrationsApi.replayOutboxEvent).toHaveBeenCalledWith(
        'evt-1',
        expect.objectContaining({ reason: 'Schema fixed upstream' }),
      );
    });

    fireEvent.click(screen.getByTestId('tab-connectors'));
    expect(await screen.findByText('D2-IRD-CBMS')).toBeTruthy();
    expect(screen.getByText('IRD-NP')).toBeTruthy();
  });
});
