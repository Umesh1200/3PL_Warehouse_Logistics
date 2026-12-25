import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import React from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { App } from '../App';
import { tokenManager } from '../services/apiClient';
import { UserType, UserStatus } from '../types/auth';

const financeStaffProfile = {
  userId: 'staff-fin-7712',
  email: 'finance@nexus3pl.local',
  firstName: 'Finance',
  lastName: 'Controller',
  userType: UserType.Staff,
  status: UserStatus.Active,
  tenantId: null,
  companyName: null,
  roles: ['FinanceManager'],
  permissions: [
    'billing:view',
    'billing:manage-rates',
    'billing:generate-invoices',
    'global:compliance:view',
    'global:legal-entities:view',
    'global:fx-rates:view',
    'facilities:view',
    'clients:view',
  ],
};

function okJson(data: unknown, status = 200): Response {
  return {
    ok: true,
    status,
    json: async () => data,
  } as Response;
}

const mockClients = {
  items: [
    { id: 'cli-np-1', accountCode: 'ACC-NP-01', companyName: 'Himalayan Logistics Pvt Ltd', currency: 'NPR' },
  ],
  totalCount: 1,
  pageNumber: 1,
  pageSize: 50,
};

const mockInvoices = [
  {
    id: 'inv-7712-1',
    clientId: 'cli-np-1',
    facilityId: 'fac-ktm',
    billingPeriodId: 'bp-7712-1',
    invoiceNumber: 'INV-2083-NP-0001',
    status: 'Issued',
    invoiceDate: '2026-12-01T00:00:00Z',
    dueDate: '2026-12-31T00:00:00Z',
    paymentTermsDays: 30,
    currency: 'NPR',
    subtotalAmount: 100000,
    taxRate: 0.13,
    taxAmount: 13000,
    totalAmount: 113000,
    paidAmount: 50000,
    creditedAmount: 0,
    outstandingBalance: 63000,
    lines: [
      {
        id: 'il-1',
        billableActivityId: 'act-1',
        activityType: 'StoragePalletDay',
        description: 'Ambient Pallet Storage (Dec)',
        quantity: 200,
        unitOfMeasure: 'PLT-DAY',
        unitPrice: 500,
        totalAmount: 100000,
      },
    ],
  },
];

const mockPeriods = [
  {
    id: 'bp-7712-1',
    clientId: 'cli-np-1',
    facilityId: 'fac-ktm',
    periodCode: 'BP-2026-12',
    name: 'December 2026 Monthly',
    startDateUtc: '2026-12-01T00:00:00Z',
    endDateUtc: '2026-12-31T23:59:59Z',
    status: 'Open',
    frequency: 'Monthly',
    activityCount: 12,
  },
];

const mockActivities = [
  {
    id: 'act-1',
    clientId: 'cli-np-1',
    facilityId: 'fac-ktm',
    billingPeriodId: 'bp-7712-1',
    activityType: 'StoragePalletDay',
    referenceType: 'Snapshot',
    referenceId: 'snap-1',
    description: 'Pallet storage accrual',
    quantity: 200,
    unitOfMeasure: 'PLT-DAY',
    unitPrice: 500,
    totalAmount: 100000,
    currency: 'NPR',
    status: 'Rated',
    occurredAtUtc: '2026-12-10T00:00:00Z',
  },
];

const mockRateCards = [
  {
    id: 'rc-7712-1',
    clientId: 'cli-np-1',
    rateCardCode: 'RC-NP-2026',
    name: 'Nepal Standard 3PL Card',
    currency: 'NPR',
    status: 'Active',
    createdAt: '2026-01-01T00:00:00Z',
    schedules: [
      {
        id: 'sch-1',
        clientId: 'cli-np-1',
        rateCardId: 'rc-7712-1',
        version: 1,
        effectiveFromUtc: '2026-01-01T00:00:00Z',
        status: 'Active',
        currency: 'NPR',
        lines: [
          {
            id: 'rcl-1',
            rateCardScheduleId: 'sch-1',
            activityType: 'StoragePalletDay',
            unitOfMeasure: 'PLT-DAY',
            rateModel: 'PerUnit',
            tierModel: 'Graduated',
            baseRate: 500,
            tiers: [],
          },
        ],
      },
    ],
  },
];

const mockPayments = [
  {
    id: 'pay-7712-1',
    clientId: 'cli-np-1',
    paymentReference: 'WIRE-2026-881',
    paymentDateUtc: '2026-12-12T00:00:00Z',
    paymentMethod: 'WireTransfer',
    currency: 'NPR',
    totalAmount: 50000,
    allocatedAmount: 50000,
    unallocatedAmount: 0,
    isReversed: false,
    allocations: [
      {
        id: 'alloc-1',
        paymentId: 'pay-7712-1',
        invoiceId: 'inv-7712-1',
        allocatedAmount: 50000,
        allocatedAtUtc: '2026-12-12T01:00:00Z',
        isReversed: false,
      },
    ],
  },
];

const mockCbmsQueue = [
  {
    id: 'cbms-7712-1',
    clientId: 'cli-np-1',
    documentType: 'Invoice',
    documentId: 'inv-7712-1',
    documentNumber: 'INV-2083-NP-0001',
    fiscalYearLabel: '2083/84',
    currency: 'NPR',
    subtotalAmount: 100000,
    taxAmount: 13000,
    totalAmount: 113000,
    isTaxBreakdownResolved: true,
    taxBreakdownStatus: 'TaxResolved',
    status: 'ReadyForDispatch',
    sellerPanSnapshot: '601234567',
    iroSoftwarePermitRefSnapshot: 'IRO-PERM-2026',
    payloadHashSha256: '0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef',
    canonicalPayloadJson: '{"doc":"INV-2083-NP-0001"}',
    createdAt: '2026-12-01T00:00:00Z',
    auditLogs: [
      {
        id: 'aud-1',
        occurredAtUtc: '2026-12-01T00:05:00Z',
        action: 'Queued',
        fromStatus: null,
        toStatus: 'ReadyForDispatch',
        actorUserId: 'staff-fin-7712',
        reason: 'Issued invoice queued',
      },
    ],
  },
];

function setupFetchMock() {
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
    const url = input.toString();
    if (url.endsWith('/api/v1/auth/me')) return okJson(financeStaffProfile);
    if (url.includes('/api/v1/facilities')) return okJson([]);
    if (url.includes('/api/v1/schemas')) return okJson([]);
    if (url.includes('/api/v1/clients')) return okJson(mockClients);
    if (url.includes('/api/v1/invoices/credit-notes')) return okJson([]);
    if (url.includes('/api/v1/invoices/inv-7712-1/disputes')) return okJson([]);
    if (url.includes('/api/v1/invoices/inv-7712-1')) return okJson(mockInvoices[0]);
    if (url.includes('/api/v1/invoices')) return okJson(mockInvoices);
    if (url.includes('/api/v1/rate-cards')) return okJson(mockRateCards);
    if (url.includes('/api/v1/billing/periods')) return okJson(mockPeriods);
    if (url.includes('/api/v1/billing/activities')) return okJson(mockActivities);
    if (url.includes('/api/v1/payments/pay-7712-1')) return okJson(mockPayments[0]);
    if (url.includes('/api/v1/payments')) return okJson(mockPayments);
    if (url.includes('/api/v1/cbms/queue/cbms-7712-1')) return okJson(mockCbmsQueue[0]);
    if (url.includes('/api/v1/cbms/queue')) return okJson(mockCbmsQueue);
    if (url.includes('/api/v1/legal-entities')) return okJson([]);
    if (url.includes('/api/v1/tax-jurisdictions')) return okJson([]);
    if (url.includes('/api/v1/tax-rate-rules')) return okJson([]);
    if (url.includes('/api/v1/client-tax-profiles')) return okJson([]);
    return okJson([]);
  });
}

describe('Phase 7.7.12: Billing & Finance Modernization', () => {
  beforeEach(() => {
    tokenManager.clearSession();
    window.sessionStorage.clear();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    tokenManager.clearSession();
    window.sessionStorage.clear();
    vi.restoreAllMocks();
  });

  it('VQA-020: renders single tablist with ARIA tabpanel wiring, keyboard navigation, and native client select', async () => {
    tokenManager.setTokens('fin-jwt', 'fin-ref');
    window.history.pushState({}, '', '/app/billing');
    setupFetchMock();

    render(<App />);

    await waitFor(() => {
      expect(screen.getByTestId('billing-workbench')).toBeTruthy();
    });

    const tablist = screen.getByRole('tablist', { name: /Billing workbench sections/i });
    const tabs = screen.getAllByRole('tab');
    expect(tablist).toBeTruthy();
    expect(tabs.length).toBe(6);

    // First tab selected and wired to matching tabpanel
    expect(tabs[0].getAttribute('aria-selected')).toBe('true');
    const panelId = tabs[0].getAttribute('aria-controls');
    expect(panelId).toBeTruthy();
    const tabpanel = screen.getByRole('tabpanel');
    expect(tabpanel.getAttribute('id')).toBe(panelId);

    // Keyboard ArrowRight moves to Rate Cards & Schedules
    fireEvent.keyDown(tablist, { key: 'ArrowRight' });
    await waitFor(() => {
      expect(tabs[1].getAttribute('aria-selected')).toBe('true');
    });

    // Keyboard End moves to Tax & Financial Masters
    fireEvent.keyDown(tablist, { key: 'End' });
    await waitFor(() => {
      expect(tabs[5].getAttribute('aria-selected')).toBe('true');
    });

    // Keyboard Home returns to Invoices, Credit Notes & Disputes
    fireEvent.keyDown(tablist, { key: 'Home' });
    await waitFor(() => {
      expect(tabs[0].getAttribute('aria-selected')).toBe('true');
    });

    // Native <select> preserved for E2E compatibility
    const clientSelect = screen.getByTestId('billing-client-select');
    expect(clientSelect.tagName).toBe('SELECT');
  });

  it('VQA-013 & VQA-010: ensures every billing table wrapper is keyboard-focusable with region label, h2 top card title, and Concept D selected row class', async () => {
    tokenManager.setTokens('fin-jwt', 'fin-ref');
    window.history.pushState({}, '', '/app/billing');
    setupFetchMock();

    const { container } = render(<App />);

    await waitFor(() => {
      expect(screen.getByTestId('billing-client-select')).toBeTruthy();
    });

    await waitFor(() => {
      const select = screen.getByTestId('billing-client-select') as HTMLSelectElement;
      expect(select.options.length).toBeGreaterThan(1);
    });

    fireEvent.change(screen.getByTestId('billing-client-select'), { target: { value: 'cli-np-1' } });

    const assertAllTablesFocusable = () => {
      const wraps = container.querySelectorAll('.billing-table-wrap');
      expect(wraps.length).toBeGreaterThan(0);
      wraps.forEach((el) => {
        expect(el.getAttribute('tabindex')).toBe('0');
        expect(el.getAttribute('role')).toBe('region');
        expect((el.getAttribute('aria-label') ?? '').trim().length).toBeGreaterThan(0);
      });
    };

    const assertPanelHasH2 = () => {
      const panel = container.querySelector('.billing-panel-tabpanel');
      expect(panel?.querySelector('h2.billing-card-title')).toBeTruthy();
    };

    // 1. Invoices & Disputes + selected row class (no inline #eef2ff)
    await waitFor(() => {
      expect(screen.getByText('INV-2083-NP-0001')).toBeTruthy();
    });
    assertAllTablesFocusable();
    assertPanelHasH2();

    fireEvent.click(screen.getByRole('button', { name: 'Detail' }));
    await waitFor(() => {
      const selectedRow = container.querySelector('tr.billing-row-selected');
      expect(selectedRow).toBeTruthy();
      expect(selectedRow?.getAttribute('style') ?? '').not.toContain('eef2ff');
    });
    assertAllTablesFocusable();

    // 2. Rate Cards & Schedules
    fireEvent.click(screen.getByRole('tab', { name: /Rate Cards & Schedules/i }));
    await waitFor(() => {
      expect(screen.getByText('RC-NP-2026')).toBeTruthy();
    });
    assertAllTablesFocusable();
    assertPanelHasH2();

    // 3. Billing Periods & Runs
    fireEvent.click(screen.getByRole('tab', { name: /Billing Periods & Runs/i }));
    await waitFor(() => {
      expect(screen.getByText('BP-2026-12')).toBeTruthy();
    });
    assertAllTablesFocusable();
    assertPanelHasH2();

    // 4. Payments & AR
    fireEvent.click(screen.getByRole('tab', { name: /Payments & AR/i }));
    await waitFor(() => {
      expect(screen.getByText('WIRE-2026-881')).toBeTruthy();
    });
    assertAllTablesFocusable();
    assertPanelHasH2();

    // 5. CBMS Readiness & Queue
    fireEvent.click(screen.getByRole('tab', { name: /CBMS Readiness & Queue/i }));
    await waitFor(() => {
      expect(screen.getByText('INV-2083-NP-0001')).toBeTruthy();
    });
    assertAllTablesFocusable();
    assertPanelHasH2();
  });
});
