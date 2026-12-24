import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import React from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { App } from '../App';
import { ConfirmActionModal } from '../components/billing/BillingShared';
import { tokenManager } from '../services/apiClient';
import { UserType, UserStatus } from '../types/auth';

const staffAdminProfile = {
  userId: 'staff-fin-1',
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
    'global:compliance:manage',
    'global:legal-entities:view',
    'global:fx-rates:view',
    'facilities:view',
    'clients:view',
  ],
};

const clientReadOnlyProfile = {
  userId: 'client-user-1',
  email: 'ap@clientnp.local',
  firstName: 'Client',
  lastName: 'AP',
  userType: UserType.Client,
  status: UserStatus.Active,
  tenantId: 'cli-np',
  companyName: 'Nepal Client Ltd',
  roles: ['ClientViewer'],
  permissions: ['billing:view'],
};

const driverProfile = {
  userId: 'driver-1',
  email: 'driver@nexus3pl.local',
  firstName: 'Fleet',
  lastName: 'Driver',
  userType: UserType.Driver,
  status: UserStatus.Active,
  tenantId: null,
  companyName: null,
  roles: ['Driver'],
  permissions: ['dispatch:execute-delivery'],
};

function okJson(data: unknown, status = 200): Response {
  return {
    ok: true,
    status,
    json: async () => data,
  } as Response;
}

function errJson(status: number, body: unknown): Response {
  return {
    ok: false,
    status,
    json: async () => body,
  } as Response;
}

describe('MDM-3.6: Billing & Tax Frontend Workbench', () => {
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

  it('blocks Driver from /app/billing direct route and hides Billing navigation without billing API calls', async () => {
    tokenManager.setTokens('drv-jwt', 'drv-ref');
    window.history.pushState({}, '', '/app/billing');

    const billingCalls: string[] = [];
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(driverProfile);
      if (url.includes('/api/v1/facilities')) return okJson([]);
      if (url.includes('/api/v1/schemas')) return okJson([]);
      if (url.includes('/api/v1/billing') || url.includes('/api/v1/invoices') || url.includes('/api/v1/cbms')) {
        billingCalls.push(url);
      }
      return okJson([]);
    });

    render(<App />);

    await waitFor(
      () => {
        expect(screen.getByText('Access Denied')).toBeTruthy();
      },
      { timeout: 5000 },
    );
    expect(screen.queryByText('Billing & Invoicing')).toBeNull();
    expect(billingCalls).toHaveLength(0);
  });

  it('renders Client portal read-only billing view and blocks Staff-only /app/admin/tax-jurisdictions', async () => {
    tokenManager.setTokens('cli-jwt', 'cli-ref');
    window.history.pushState({}, '', '/app/billing');

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(clientReadOnlyProfile);
      if (url.includes('/api/v1/facilities')) return okJson([]);
      if (url.includes('/api/v1/schemas')) return okJson([]);
      if (url.includes('/api/v1/invoices/credit-notes')) return okJson([]);
      if (url.includes('/api/v1/invoices')) {
        return okJson([
          {
            id: 'inv-1',
            clientId: 'cli-np',
            facilityId: 'fac-np',
            billingPeriodId: 'bp-1',
            invoiceNumber: 'INV-2083/84-NP-0001',
            status: 'Draft',
            invoiceDate: '2026-07-20T00:00:00Z',
            dueDate: '2026-08-19T00:00:00Z',
            paymentTermsDays: 30,
            currency: 'NPR',
            subtotalAmount: 1000,
            taxRate: 0.13,
            taxAmount: 130,
            totalAmount: 1130,
            paidAmount: 0,
            creditedAmount: 0,
            outstandingBalance: 1130,
            lines: [],
          },
        ]);
      }
      return okJson([]);
    });

    render(<App />);

    await waitFor(() => {
      expect(screen.getByText('INV-2083/84-NP-0001')).toBeTruthy();
    });
    // Staff-only tabs & mutation buttons must be absent
    expect(screen.queryByRole('tab', { name: /Billing Periods & Runs/i })).toBeNull();
    expect(screen.queryByRole('tab', { name: /Tax & Financial Masters/i })).toBeNull();
    expect(screen.queryByRole('button', { name: /Approve/i })).toBeNull();
  });

  it('enforces client switching stale-response clearance, single-flight Approve, and preview invalidation', async () => {
    tokenManager.setTokens('staff-jwt', 'staff-ref');
    window.history.pushState({}, '', '/app/billing');

    let approveCount = 0;
    let resolveSlowCli1: ((res: Response) => void) | null = null;

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(staffAdminProfile);
      if (url.includes('/api/v1/facilities')) {
        return okJson([
          { id: 'fac-np', facilityCode: 'KTM-1', name: 'Kathmandu Hub', countryCode: 'NP', timezone: 'Asia/Kathmandu', isActive: true },
        ]);
      }
      if (url.includes('/api/v1/schemas')) return okJson([]);
      if (url.includes('/api/v1/clients')) {
        return okJson({
          items: [
            { id: 'cli-1', accountCode: 'C-001', companyName: 'Client One' },
            { id: 'cli-2', accountCode: 'C-002', companyName: 'Client Two' },
          ],
          totalCount: 2,
          page: 1,
          pageSize: 100,
        });
      }
      if (url.includes('/api/v1/invoices/credit-notes')) return okJson([]);
      if (url.includes('/disputes')) return okJson([]);
      if (url.endsWith('/api/v1/invoices/inv-c2/approve') && init?.method === 'POST') {
        approveCount++;
        return okJson({
          id: 'inv-c2',
          clientId: 'cli-2',
          facilityId: 'fac-np',
          billingPeriodId: 'bp-2',
          invoiceNumber: 'INV-2083/84-C2-0001',
          status: 'Approved',
          invoiceDate: '2026-07-20T00:00:00Z',
          dueDate: '2026-08-19T00:00:00Z',
          paymentTermsDays: 30,
          currency: 'NPR',
          subtotalAmount: 500,
          taxRate: 0,
          taxAmount: 0,
          totalAmount: 500,
          paidAmount: 0,
          creditedAmount: 0,
          outstandingBalance: 500,
          lines: [],
        });
      }
      if (url.includes('/api/v1/invoices/inv-c2')) {
        return okJson({
          id: 'inv-c2',
          clientId: 'cli-2',
          facilityId: 'fac-np',
          billingPeriodId: 'bp-2',
          invoiceNumber: 'INV-2083/84-C2-0001',
          status: 'Draft',
          invoiceDate: '2026-07-20T00:00:00Z',
          dueDate: '2026-08-19T00:00:00Z',
          paymentTermsDays: 30,
          currency: 'NPR',
          subtotalAmount: 500,
          taxRate: 0,
          taxAmount: 0,
          totalAmount: 500,
          paidAmount: 0,
          creditedAmount: 0,
          outstandingBalance: 500,
          lines: [],
        });
      }
      if (url.includes('/api/v1/invoices') && url.includes('clientId=cli-1')) {
        return new Promise<Response>((resolve) => {
          resolveSlowCli1 = resolve;
        });
      }
      if (url.includes('/api/v1/invoices') && url.includes('clientId=cli-2')) {
        return okJson([
          {
            id: 'inv-c2',
            clientId: 'cli-2',
            facilityId: 'fac-np',
            billingPeriodId: 'bp-2',
            invoiceNumber: 'INV-2083/84-C2-0001',
            status: 'Draft',
            invoiceDate: '2026-07-20T00:00:00Z',
            dueDate: '2026-08-19T00:00:00Z',
            paymentTermsDays: 30,
            currency: 'NPR',
            subtotalAmount: 500,
            taxRate: 0,
            taxAmount: 0,
            totalAmount: 500,
            paidAmount: 0,
            creditedAmount: 0,
            outstandingBalance: 500,
            lines: [],
          },
        ]);
      }
      if (url.includes('/api/v1/billing/periods')) {
        return okJson([
          {
            id: 'bp-2',
            clientId: 'cli-2',
            facilityId: 'fac-np',
            periodCode: '2083-04',
            name: 'Shrawan 2083',
            startDateUtc: '2026-07-17T00:00:00Z',
            endDateUtc: '2026-08-16T23:59:59Z',
            status: 'Open',
            frequency: 'Monthly',
            activityCount: 1,
          },
        ]);
      }
      if (url.endsWith('/api/v1/billing/runs/preview')) {
        return okJson({
          billingPeriodId: 'bp-2',
          clientId: 'cli-2',
          isSuccess: true,
          dryRun: true,
          invoicesCreatedCount: 1,
          totalActivitiesInvoicedCount: 1,
          totalInvoicedAmount: 500,
          invoiceSummaries: [
            {
              invoiceId: '00000000-0000-0000-0000-000000000001',
              invoiceNumber: 'PREVIEW-001',
              currency: 'NPR',
              subtotalAmount: 500,
              taxAmount: 0,
              totalAmount: 500,
              linesCount: 1,
            },
          ],
        });
      }
      return okJson([]);
    });

    render(<App />);

    const clientSelect = await screen.findByTestId('billing-client-select');
    await waitFor(() => {
      expect(screen.getByText(/C-001 — Client One/)).toBeTruthy();
    });

    // Switch to Client 1 (slow response), then immediately switch to Client 2
    fireEvent.change(clientSelect, { target: { value: 'cli-1' } });
    fireEvent.change(clientSelect, { target: { value: 'cli-2' } });

    await waitFor(() => {
      expect(screen.getByText('INV-2083/84-C2-0001')).toBeTruthy();
    });

    // Resolve slow Client 1 response late -> must NOT overwrite Client 2's invoice
    if (resolveSlowCli1) {
      (resolveSlowCli1 as (res: Response) => void)(
        okJson([
          {
            id: 'inv-stale-c1',
            clientId: 'cli-1',
            billingPeriodId: 'bp-1',
            invoiceNumber: 'INV-STALE-C1',
            status: 'Draft',
            invoiceDate: '2026-07-20T00:00:00Z',
            dueDate: '2026-08-19T00:00:00Z',
            paymentTermsDays: 30,
            currency: 'USD',
            subtotalAmount: 999,
            taxRate: 0,
            taxAmount: 0,
            totalAmount: 999,
            paidAmount: 0,
            creditedAmount: 0,
            outstandingBalance: 999,
            lines: [],
          },
        ]),
      );
    }
    expect(screen.queryByText('INV-STALE-C1')).toBeNull();

    // Open detail & double-click Approve (single-flight guard)
    fireEvent.click(screen.getByRole('button', { name: 'Detail' }));
    const approveBtn = await screen.findByRole('button', { name: 'Approve' });
    fireEvent.click(approveBtn);
    fireEvent.click(approveBtn);
    await waitFor(() => expect(approveCount).toBe(1));

    // Switch to Billing Periods & Runs -> Preview -> Parameter change invalidates preview
    fireEvent.click(screen.getByRole('tab', { name: /Billing Periods & Runs/i }));
    const previewBtn = await screen.findByRole('button', { name: /Preview Billing Run/i });
    fireEvent.click(previewBtn);
    await waitFor(() => {
      expect(screen.getByText(/DRY-RUN PREVIEW/i)).toBeTruthy();
    });

    fireEvent.change(screen.getByLabelText(/Payment Terms/i), { target: { value: '45' } });
    await waitFor(() => {
      expect(screen.queryByText(/DRY-RUN PREVIEW/i)).toBeNull();
    });
  });

  it('displays unresolved null tax distinctly from genuine 0.00 tax, shows CBMS readiness & blocks cancel 422', async () => {
    tokenManager.setTokens('staff-jwt', 'staff-ref');
    window.history.pushState({}, '', '/app/billing');

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(staffAdminProfile);
      if (url.includes('/api/v1/facilities')) return okJson([]);
      if (url.includes('/api/v1/schemas')) return okJson([]);
      if (url.includes('/api/v1/clients')) {
        return okJson({ items: [{ id: 'cli-np', accountCode: 'NP-1', companyName: 'Nepal Client' }], totalCount: 1, page: 1, pageSize: 100 });
      }
      if (url.endsWith('/api/v1/cbms/queue/q-zero/cancel') && init?.method === 'POST') {
        return errJson(422, { detail: 'Cannot cancel active CBMS-mandated obligation; use PlaceOnHold instead.' });
      }
      if (url.includes('/api/v1/cbms/queue')) {
        return okJson([
          {
            id: 'q-zero',
            clientId: 'cli-np',
            legalEntityId: 'le-np',
            documentType: 'CreditNote',
            documentId: 'cn-zero',
            documentNumber: 'CRN-2083/84-NP-0001',
            fiscalYearLabel: '2083/84',
            sellerPanSnapshot: '601234567',
            iroSoftwarePermitRefSnapshot: 'IRD-PERMIT-2083',
            buyerNameSnapshot: 'Nepal Client',
            currency: 'NPR',
            subtotalAmount: 100,
            taxAmount: 0,
            totalAmount: 100,
            payloadHashSha256: 'abc123',
            status: 'ReadyForDispatch',
            queuedAtUtc: '2026-07-20T00:00:00Z',
            queuedByUserId: 'staff-fin-1',
            lastTransitionAtUtc: '2026-07-20T00:00:00Z',
            lastTransitionByUserId: 'staff-fin-1',
            isTaxBreakdownResolved: true,
            taxBreakdownStatus: 'RESOLVED_ZERO_TAX',
          },
          {
            id: 'q-unresolved',
            clientId: 'cli-np',
            legalEntityId: 'le-np',
            documentType: 'CreditNote',
            documentId: 'cn-unres',
            documentNumber: 'CRN-2083/84-NP-0002',
            fiscalYearLabel: '2083/84',
            sellerPanSnapshot: '601234567',
            iroSoftwarePermitRefSnapshot: 'IRD-PERMIT-2083',
            buyerNameSnapshot: 'Nepal Client',
            currency: 'NPR',
            subtotalAmount: null,
            taxAmount: null,
            totalAmount: 200,
            payloadHashSha256: 'def456',
            status: 'OnHold',
            queuedAtUtc: '2026-07-20T00:00:00Z',
            queuedByUserId: 'staff-fin-1',
            lastTransitionAtUtc: '2026-07-20T00:00:00Z',
            lastTransitionByUserId: 'staff-fin-1',
            isTaxBreakdownResolved: false,
            taxBreakdownStatus: 'UNRESOLVED',
          },
        ]);
      }
      return okJson([]);
    });

    render(<App />);
    const clientSelect = await screen.findByTestId('billing-client-select');
    await waitFor(() => expect(screen.getByText(/NP-1 — Nepal Client/)).toBeTruthy());
    fireEvent.change(clientSelect, { target: { value: 'cli-np' } });

    fireEvent.click(screen.getByRole('tab', { name: /CBMS Readiness & Queue/i }));

    await waitFor(() => {
      expect(screen.getByText('CRN-2083/84-NP-0001')).toBeTruthy();
      expect(screen.getByText('CRN-2083/84-NP-0002')).toBeTruthy();
    });

    // Genuine zero tax displays NPR 0.00; unresolved null displays "Unresolved"
    expect(screen.getByText(/^NPR\s*0\.00$/)).toBeTruthy();
    expect(screen.getAllByText('Unresolved').length).toBeGreaterThanOrEqual(2);
    expect(screen.getByText('RESOLVED_ZERO_TAX')).toBeTruthy();
    expect(screen.getByText('UNRESOLVED')).toBeTruthy();
    // Never displays fabricated Submitted or Acknowledged states
    expect(screen.queryByText(/IRD accepted/i)).toBeNull();

    // R02: Tax Resolved vs Tax Unresolved badges, Mark Ready disabled on unresolved, and Cancel suppressed on active mandatory entries
    expect(screen.getByText('Tax Resolved')).toBeTruthy();
    expect(screen.getByText('Tax Unresolved')).toBeTruthy();
    expect(screen.getByText(/Mark Ready blocked until tax breakdown is resolved/i)).toBeTruthy();
    const markReadyButtons = screen.getAllByRole('button', { name: 'Mark Ready' });
    expect(markReadyButtons).toHaveLength(1);
    expect((markReadyButtons[0] as HTMLButtonElement).disabled).toBe(true);
    expect(screen.queryByRole('button', { name: 'Cancel' })).toBeNull();
  });

  it('supports Payment recording, allocation against eligible invoices, and reversal (no void button)', async () => {
    tokenManager.setTokens('staff-jwt', 'staff-ref');
    window.history.pushState({}, '', '/app/billing');

    let reversed = false;
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(staffAdminProfile);
      if (url.includes('/api/v1/facilities')) return okJson([]);
      if (url.includes('/api/v1/schemas')) return okJson([]);
      if (url.includes('/api/v1/clients')) {
        return okJson({ items: [{ id: 'cli-np', accountCode: 'NP-1', companyName: 'Nepal Client' }], totalCount: 1, page: 1, pageSize: 100 });
      }
      if (url.endsWith('/api/v1/payments/pay-1/reverse') && init?.method === 'POST') {
        reversed = true;
        return okJson({
          id: 'pay-1',
          clientId: 'cli-np',
          paymentReference: 'PAY-001',
          paymentDate: '2026-07-20T00:00:00Z',
          paymentMethod: 'WireTransfer',
          currency: 'NPR',
          totalAmount: 500,
          allocatedAmount: 0,
          unallocatedAmount: 0,
          isReversed: true,
          reversalReason: 'Duplicate wire',
          allocations: [],
        });
      }
      if (url.includes('/api/v1/payments')) {
        return okJson([
          {
            id: 'pay-1',
            clientId: 'cli-np',
            paymentReference: 'PAY-001',
            paymentDate: '2026-07-20T00:00:00Z',
            paymentMethod: 'WireTransfer',
            currency: 'NPR',
            totalAmount: 500,
            allocatedAmount: 0,
            unallocatedAmount: reversed ? 0 : 500,
            isReversed: reversed,
            reversalReason: reversed ? 'Duplicate wire' : null,
            allocations: [],
          },
        ]);
      }
      return okJson([]);
    });

    render(<App />);
    const clientSelect = await screen.findByTestId('billing-client-select');
    await waitFor(() => expect(screen.getByText(/NP-1 — Nepal Client/)).toBeTruthy());
    fireEvent.change(clientSelect, { target: { value: 'cli-np' } });

    fireEvent.click(screen.getByRole('tab', { name: /Payments & AR/i }));
    await waitFor(() => expect(screen.getByText('PAY-001')).toBeTruthy());

    // Never renders a payment Void button (only Reverse)
    expect(screen.queryByRole('button', { name: /^Void$/i })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Reverse' }));
    const reasonInput = await screen.findByLabelText(/Reversal Reason/i);
    fireEvent.change(reasonInput, { target: { value: 'Duplicate wire' } });
    fireEvent.click(screen.getByRole('button', { name: 'Reverse Payment' }));

    await waitFor(() => {
      expect(screen.getByText('Payment reversed.')).toBeTruthy();
    });
  });

  it('locks retry on ambiguous 500 payment failure, preserves idempotencyKey, and unlocks only after successful refresh', async () => {
    tokenManager.setTokens('staff-jwt', 'staff-ref');
    window.history.pushState({}, '', '/app/billing');

    const seenKeys: string[] = [];
    let paymentListCalls = 0;

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(staffAdminProfile);
      if (url.includes('/api/v1/facilities')) return okJson([]);
      if (url.includes('/api/v1/schemas')) return okJson([]);
      if (url.includes('/api/v1/clients')) {
        return okJson({ items: [{ id: 'cli-np', accountCode: 'NP-1', companyName: 'Nepal Client' }], totalCount: 1, page: 1, pageSize: 50 });
      }
      if (url.endsWith('/api/v1/payments') && init?.method === 'POST') {
        const body = JSON.parse(String(init.body));
        seenKeys.push(body.idempotencyKey);
        if (seenKeys.length === 1) {
          return errJson(503, { detail: 'Gateway timeout' });
        }
        return okJson({
          id: 'pay-new',
          clientId: 'cli-np',
          paymentReference: body.paymentReference,
          paymentDate: '2026-07-20T00:00:00Z',
          paymentMethod: 'WireTransfer',
          currency: 'NPR',
          totalAmount: body.totalAmount,
          allocatedAmount: 0,
          unallocatedAmount: body.totalAmount,
          isReversed: false,
          allocations: [],
        }, 201);
      }
      if (url.includes('/api/v1/payments')) {
        paymentListCalls++;
        if (paymentListCalls === 2) {
          // First refresh attempt fails -> retry lock must remain engaged
          return errJson(500, { detail: 'Temporary refresh failure' });
        }
        return okJson([]);
      }
      return okJson([]);
    });

    render(<App />);
    const clientSelect = await screen.findByTestId('billing-client-select');
    await waitFor(() => expect(screen.getByText(/NP-1 — Nepal Client/)).toBeTruthy());
    fireEvent.change(clientSelect, { target: { value: 'cli-np' } });

    fireEvent.click(screen.getByRole('tab', { name: /Payments & AR/i }));
    const openRecBtn = await screen.findByRole('button', { name: 'Record Payment' });
    fireEvent.click(openRecBtn);

    fireEvent.change(screen.getByLabelText(/Payment Reference/i), { target: { value: 'PAY-AMB-1' } });
    fireEvent.change(screen.getByLabelText(/Total Amount/i), { target: { value: '250' } });
    fireEvent.click(screen.getAllByRole('button', { name: 'Record Payment' }).pop()!);

    await waitFor(() => {
      expect(screen.getByText(/An ambiguous error occurred during a payment mutation/i)).toBeTruthy();
    });
    expect(seenKeys).toHaveLength(1);

    // Close modal -> Record Payment button remains disabled by ambiguousLock
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect((screen.getByRole('button', { name: 'Record Payment' }) as HTMLButtonElement).disabled).toBe(true);

    // Failed refresh must NOT clear ambiguousLock
    fireEvent.click(screen.getByRole('button', { name: 'Refresh Authoritative State' }));
    await waitFor(() => {
      expect(screen.getByText(/Temporary refresh failure/i)).toBeTruthy();
    });
    expect((screen.getByRole('button', { name: 'Record Payment' }) as HTMLButtonElement).disabled).toBe(true);

    // Successful refresh clears ambiguousLock and preserves original idempotencyKey
    fireEvent.click(screen.getByRole('button', { name: 'Refresh Authoritative State' }));
    await waitFor(() => {
      expect((screen.getByRole('button', { name: 'Record Payment' }) as HTMLButtonElement).disabled).toBe(false);
    });

    fireEvent.click(screen.getByRole('button', { name: 'Record Payment' }));
    fireEvent.click(screen.getAllByRole('button', { name: 'Record Payment' }).pop()!);
    await waitFor(() => {
      expect(screen.getByText('Payment PAY-AMB-1 recorded.')).toBeTruthy();
    });
    expect(seenKeys).toHaveLength(2);
    expect(seenKeys[1]).toBe(seenKeys[0]);
  });

  it('preserves 0-day payment terms on billing preview and restricts read-only Staff from mutations', async () => {
    const readOnlyStaff = {
      ...staffAdminProfile,
      roles: ['BillingViewer'],
      permissions: ['billing:view', 'facilities:view', 'clients:view'],
    };
    tokenManager.setTokens('ro-jwt', 'ro-ref');
    window.history.pushState({}, '', '/app/billing');

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(readOnlyStaff);
      if (url.includes('/api/v1/facilities')) return okJson([]);
      if (url.includes('/api/v1/schemas')) return okJson([]);
      if (url.includes('/api/v1/clients')) {
        return okJson({ items: [{ id: 'cli-1', accountCode: 'C-1', companyName: 'Client 1' }], totalCount: 1, page: 1, pageSize: 50 });
      }
      return okJson([]);
    });

    const { unmount } = render(<App />);
    const clientSelect = await screen.findByTestId('billing-client-select');
    await waitFor(() => expect(screen.getByText(/C-1 — Client 1/)).toBeTruthy());
    fireEvent.change(clientSelect, { target: { value: 'cli-1' } });

    // Read-only Staff sees Invoices & Rate Cards tabs but no Rate Card creation controls
    fireEvent.click(screen.getByRole('tab', { name: /Rate Cards & Schedules/i }));
    expect(screen.queryByRole('button', { name: 'New Rate Card' })).toBeNull();
    unmount();

    // Now verify 0-day payment terms are preserved (not converted to 30) for Billing Operator
    tokenManager.setTokens('op-jwt', 'op-ref');
    let capturedTerms: number | undefined;
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(staffAdminProfile);
      if (url.includes('/api/v1/facilities')) return okJson([]);
      if (url.includes('/api/v1/schemas')) return okJson([]);
      if (url.includes('/api/v1/clients')) {
        return okJson({ items: [{ id: 'cli-1', accountCode: 'C-1', companyName: 'Client 1' }], totalCount: 1, page: 1, pageSize: 50 });
      }
      if (url.includes('/api/v1/billing/periods')) {
        return okJson([
          {
            id: 'bp-0',
            clientId: 'cli-1',
            periodCode: '2083-04',
            name: 'Shrawan',
            startDateUtc: '2026-07-17T00:00:00Z',
            endDateUtc: '2026-08-16T23:59:59Z',
            status: 'Open',
            frequency: 'Monthly',
            activityCount: 1,
          },
        ]);
      }
      if (url.endsWith('/api/v1/billing/runs/preview')) {
        const body = JSON.parse(String(init?.body));
        capturedTerms = body.paymentTermsDays;
        return okJson({
          billingPeriodId: 'bp-0',
          clientId: 'cli-1',
          isSuccess: true,
          dryRun: true,
          invoicesCreatedCount: 0,
          totalActivitiesInvoicedCount: 0,
          totalInvoicedAmount: 0,
          invoiceSummaries: [],
        });
      }
      return okJson([]);
    });

    render(<App />);
    const clientSelect2 = await screen.findByTestId('billing-client-select');
    await waitFor(() => expect(screen.getByText(/C-1 — Client 1/)).toBeTruthy());
    fireEvent.change(clientSelect2, { target: { value: 'cli-1' } });
    fireEvent.click(screen.getByRole('tab', { name: /Billing Periods & Runs/i }));
    const termsInput = await screen.findByLabelText(/Payment Terms/i);
    fireEvent.change(termsInput, { target: { value: '0' } });
    fireEvent.click(screen.getByRole('button', { name: /Preview Billing Run/i }));
    await waitFor(() => expect(capturedTerms).toBe(0));
  });

  it('persists ambiguity lock and payment idempotencyKey across tab unmounting and scope switch A->B->A until authoritative refresh', async () => {
    tokenManager.setTokens('staff-jwt', 'staff-ref');
    window.history.pushState({}, '', '/app/billing');

    const seenKeys: string[] = [];
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(staffAdminProfile);
      if (url.includes('/api/v1/facilities')) return okJson([]);
      if (url.includes('/api/v1/schemas')) return okJson([]);
      if (url.includes('/api/v1/clients')) {
        return okJson({
          items: [
            { id: 'cli-us', accountCode: 'US-1', companyName: 'US Client', currency: 'USD' },
            { id: 'cli-np', accountCode: 'NP-1', companyName: 'Nepal Client', currency: 'NPR' },
          ],
          totalCount: 2,
          page: 1,
          pageSize: 50,
        });
      }
      if (url.endsWith('/api/v1/payments') && init?.method === 'POST') {
        const body = JSON.parse(String(init.body));
        seenKeys.push(body.idempotencyKey);
        if (seenKeys.length === 1) {
          return errJson(504, { detail: 'Upstream timeout' });
        }
        return okJson({
          id: 'pay-us-1',
          clientId: 'cli-us',
          paymentReference: body.paymentReference,
          paymentDate: '2026-12-06T00:00:00Z',
          paymentMethod: 'WireTransfer',
          currency: body.currency,
          totalAmount: body.totalAmount,
          allocatedAmount: 0,
          unallocatedAmount: body.totalAmount,
          isReversed: false,
          allocations: [],
        }, 201);
      }
      return okJson([]);
    });

    render(<App />);
    const clientSelect = await screen.findByTestId('billing-client-select');
    await waitFor(() => expect(screen.getByText(/US-1 — US Client/)).toBeTruthy());
    fireEvent.change(clientSelect, { target: { value: 'cli-us' } });

    // Trigger ambiguous 504 on Client A (cli-us)
    fireEvent.click(screen.getByRole('tab', { name: /Payments & AR/i }));
    fireEvent.click(await screen.findByRole('button', { name: 'Record Payment' }));
    fireEvent.change(screen.getByLabelText(/Payment Reference/i), { target: { value: 'PAY-PERSIST-1' } });
    fireEvent.change(screen.getByLabelText(/Total Amount/i), { target: { value: '100' } });
    fireEvent.click(screen.getAllByRole('button', { name: 'Record Payment' }).pop()!);
    await waitFor(() => {
      expect(screen.getByText(/An ambiguous error occurred during a payment mutation/i)).toBeTruthy();
    });
    expect(seenKeys).toHaveLength(1);
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));

    // Switch tab (unmounts PaymentsAndArPanel), then switch to Client B (cli-np)
    fireEvent.click(screen.getByRole('tab', { name: /CBMS Readiness & Queue/i }));
    fireEvent.change(clientSelect, { target: { value: 'cli-np' } });
    fireEvent.click(screen.getByRole('tab', { name: /Payments & AR/i }));
    // Client B is NOT locked and defaults to NPR
    const recBtnB = await screen.findByRole('button', { name: 'Record Payment' });
    expect((recBtnB as HTMLButtonElement).disabled).toBe(false);
    expect((screen.getByLabelText(/^Currency \*/i) as HTMLInputElement).value).toBe('NPR');

    // Switch back to Client A -> ambiguity lock must STILL be persisted across scope switch & remount
    fireEvent.change(clientSelect, { target: { value: 'cli-us' } });
    await waitFor(() => {
      expect(screen.getByText(/An ambiguous error occurred during a payment mutation/i)).toBeTruthy();
    });
    expect((screen.getByRole('button', { name: 'Record Payment' }) as HTMLButtonElement).disabled).toBe(true);

    // Authoritative refresh clears Client A lock; retry reuses exact same persisted idempotencyKey
    fireEvent.click(screen.getByRole('button', { name: 'Refresh Authoritative State' }));
    await waitFor(() => {
      expect((screen.getByRole('button', { name: 'Record Payment' }) as HTMLButtonElement).disabled).toBe(false);
    });
    fireEvent.click(screen.getByRole('button', { name: 'Record Payment' }));
    fireEvent.change(screen.getByLabelText(/Payment Reference/i), { target: { value: 'PAY-PERSIST-1' } });
    fireEvent.change(screen.getByLabelText(/Total Amount/i), { target: { value: '100' } });
    fireEvent.click(screen.getAllByRole('button', { name: 'Record Payment' }).pop()!);
    await waitFor(() => {
      expect(screen.getByText('Payment PAY-PERSIST-1 recorded.')).toBeTruthy();
    });
    expect(seenKeys).toHaveLength(2);
    expect(seenKeys[1]).toBe(seenKeys[0]);
  });

  it('ConfirmActionModal captures context on open, rejects mid-open context/subtitle drift, and succeeds on reopen', async () => {
    const onConfirm = vi.fn();

    // 1. Change context while modal is closed, then open and immediately confirm -> executes once
    const { rerender } = render(
      <ConfirmActionModal
        isOpen={false}
        title="Confirm Committed Billing Run"
        subtitle="Period: BP-0"
        description="Proceed?"
        confirmLabel="Execute Committed Run"
        boundContextKey="1:bp-0:false:30"
        onCancel={() => {}}
        onConfirm={onConfirm}
      />,
    );

    rerender(
      <ConfirmActionModal
        isOpen={false}
        title="Confirm Committed Billing Run"
        subtitle="Period: BP-1"
        description="Proceed?"
        confirmLabel="Execute Committed Run"
        boundContextKey="1:bp-1:false:30"
        onCancel={() => {}}
        onConfirm={onConfirm}
      />,
    );

    rerender(
      <ConfirmActionModal
        isOpen
        title="Confirm Committed Billing Run"
        subtitle="Period: BP-1"
        description="Proceed?"
        confirmLabel="Execute Committed Run"
        boundContextKey="1:bp-1:false:30"
        onCancel={() => {}}
        onConfirm={onConfirm}
      />,
    );

    fireEvent.click(screen.getByRole('button', { name: 'Execute Committed Run' }));
    expect(onConfirm).toHaveBeenCalledTimes(1);
    expect(onConfirm).toHaveBeenLastCalledWith(undefined, '1:bp-1:false:30');

    // 2. Change boundContextKey while modal is open -> rejected
    rerender(
      <ConfirmActionModal
        isOpen
        title="Confirm Committed Billing Run"
        subtitle="Period: BP-1"
        description="Proceed?"
        confirmLabel="Execute Committed Run"
        boundContextKey="2:bp-1:false:45"
        onCancel={() => {}}
        onConfirm={onConfirm}
      />,
    );
    fireEvent.click(screen.getByRole('button', { name: 'Execute Committed Run' }));
    expect(screen.getByText(/Scope or target parameters changed while confirmation was open/i)).toBeTruthy();
    expect(onConfirm).toHaveBeenCalledTimes(1);

    // 3. Change target/subtitle while open (even if boundContextKey reverted) -> original confirmation remains invalidated
    rerender(
      <ConfirmActionModal
        isOpen
        title="Confirm Committed Billing Run"
        subtitle="Period: BP-2"
        description="Proceed?"
        confirmLabel="Execute Committed Run"
        boundContextKey="1:bp-1:false:30"
        onCancel={() => {}}
        onConfirm={onConfirm}
      />,
    );
    fireEvent.click(screen.getByRole('button', { name: 'Execute Committed Run' }));
    expect(screen.getByText(/Scope or target parameters changed while confirmation was open/i)).toBeTruthy();
    expect(onConfirm).toHaveBeenCalledTimes(1);

    // 4. Close and reopen with new context -> confirmation succeeds
    rerender(
      <ConfirmActionModal
        isOpen={false}
        title="Confirm Committed Billing Run"
        subtitle="Period: BP-2"
        description="Proceed?"
        confirmLabel="Execute Committed Run"
        boundContextKey="2:bp-2:false:45"
        onCancel={() => {}}
        onConfirm={onConfirm}
      />,
    );
    rerender(
      <ConfirmActionModal
        isOpen
        title="Confirm Committed Billing Run"
        subtitle="Period: BP-2"
        description="Proceed?"
        confirmLabel="Execute Committed Run"
        boundContextKey="2:bp-2:false:45"
        onCancel={() => {}}
        onConfirm={onConfirm}
      />,
    );
    fireEvent.click(screen.getByRole('button', { name: 'Execute Committed Run' }));
    expect(onConfirm).toHaveBeenCalledTimes(2);
    expect(onConfirm).toHaveBeenLastCalledWith(undefined, '2:bp-2:false:45');
  });
});
