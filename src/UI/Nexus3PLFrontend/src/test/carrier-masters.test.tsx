import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import React from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { App } from '../App';
import { Modal } from '../components/common/Modal';
import { tokenManager } from '../services/apiClient';
import { UserType, UserStatus } from '../types/auth';

const staffAdminProfile = {
  userId: 'staff-1',
  email: 'ops@nexus3pl.local',
  firstName: 'Ops',
  lastName: 'Admin',
  userType: UserType.Staff,
  status: UserStatus.Active,
  tenantId: null,
  companyName: null,
  roles: ['Admin'],
  permissions: ['dispatch:view', 'dispatch:manage-runs', 'billing:view', 'billing:manage-rates', 'facilities:view'],
};

const clientProfile = {
  userId: 'cli-1',
  email: 'client@nexus3pl.local',
  firstName: 'Client',
  lastName: 'User',
  userType: UserType.Client,
  status: UserStatus.Active,
  tenantId: 'tenant-1',
  companyName: 'Client Co',
  roles: ['ClientViewer'],
  permissions: ['billing:view'],
};

function okJson(data: unknown, status = 200): Response {
  return { ok: true, status, json: async () => data } as Response;
}

describe('MDM-4.1: Carrier, Service, Zone & Rate Masters Admin UI', () => {
  beforeEach(() => {
    tokenManager.clearSession();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    tokenManager.clearSession();
    vi.restoreAllMocks();
  });

  it('blocks Client portal users with 403 Forbidden on /app/admin/carriers', async () => {
    tokenManager.setTokens('cli-jwt', 'cli-ref');
    window.history.pushState({}, '', '/app/admin/carriers');

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(clientProfile);
      return okJson([]);
    });

    render(<App />);
    expect(await screen.findByText('403 Forbidden')).toBeTruthy();
  });

  it('creates & activates carrier, creates zone, creates rate agreement, and resolves dynamic quote', async () => {
    tokenManager.setTokens('staff-jwt', 'staff-ref');
    window.history.pushState({}, '', '/app/admin/carriers');

    const carriers: Array<Record<string, unknown>> = [];
    const zones: Array<Record<string, unknown>> = [];
    const agreements: Array<Record<string, unknown>> = [];

    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(staffAdminProfile);
      if (url.includes('/api/v1/facilities')) return okJson([]);
      if (url.includes('/api/v1/schemas')) return okJson([]);

      if (url.endsWith('/api/v1/carriers') && init?.method === 'POST') {
        const body = JSON.parse(String(init.body));
        const created = {
          id: 'car-np-1',
          ...body,
          status: 'Draft',
          isActive: false,
          supportsLabelGeneration: true,
          supportsRateShopping: true,
          supportsTrackingWebhooks: false,
          configRevision: 1,
          services: [],
        };
        carriers.push(created);
        return okJson(created, 201);
      }
      if (url.endsWith('/api/v1/carriers/car-np-1/activate') && init?.method === 'POST') {
        carriers[0].status = 'Active';
        carriers[0].isActive = true;
        return okJson(carriers[0]);
      }
      if (url.endsWith('/api/v1/carriers/resolve-quote') && init?.method === 'POST') {
        return okJson({
          resolvedZone: { zoneId: 'zn-1', zoneCode: 'NP-KTM', zoneName: 'KTM Metro', zoneType: 'Metro', defaultTransitDays: 1, matchedRuleId: 'r-1', matchScore: 44 },
          quotes: [
            {
              carrierMasterId: 'car-np-1',
              carrierCode: 'NP-PATHAO',
              carrierName: 'Pathao Parcel',
              integrationMode: 'Simulated',
              serviceCode: 'EXP',
              serviceName: 'Express',
              serviceLevel: 'NextDayAir',
              resolvedZoneId: 'zn-1',
              resolvedZoneCode: 'NP-KTM',
              agreementId: 'ag-1',
              agreementCode: 'AGR-NP-1',
              totalAmount: 500,
              currency: 'NPR',
              estimatedDeliveryDays: 1,
              isGuaranteed: true,
              isSimulatedFallback: false,
            },
          ],
        });
      }
      if (url.includes('/api/v1/carriers')) return okJson(carriers);
      if (url.endsWith('/api/v1/shipping-zones') && init?.method === 'POST') {
        const body = JSON.parse(String(init.body));
        const z = { id: 'zn-1', ...body, isActive: true, rules: [] };
        zones.push(z);
        return okJson(z, 201);
      }
      if (url.includes('/api/v1/shipping-zones')) return okJson(zones);
      if (url.endsWith('/api/v1/carrier-rate-agreements') && init?.method === 'POST') {
        const body = JSON.parse(String(init.body));
        const a = { id: 'ag-1', ...body, isActive: true, version: 1, tiers: [], effectiveFromUtc: body.effectiveFromUtc ?? '2026-01-01T00:00:00Z' };
        agreements.push(a);
        return okJson(a, 201);
      }
      if (url.includes('/api/v1/carrier-rate-agreements')) return okJson(agreements);
      return okJson([]);
    });

    render(<App />);
    expect(await screen.findByTestId('carrier-master-admin')).toBeTruthy();

    fireEvent.click(await screen.findByRole('button', { name: 'New Carrier' }));
    fireEvent.change(screen.getByLabelText(/Carrier Code/i), { target: { value: 'NP-PATHAO' } });
    fireEvent.change(screen.getByLabelText(/^Name \*/i), { target: { value: 'Pathao Parcel' } });
    fireEvent.change(screen.getByLabelText(/Default Currency/i), { target: { value: 'NPR' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create Carrier' }));

    expect(await screen.findByText('Carrier NP-PATHAO created in Draft.')).toBeTruthy();

    fireEvent.click(screen.getByRole('button', { name: 'Activate' }));
    expect(await screen.findByText('Carrier NP-PATHAO activated.')).toBeTruthy();

    // Dynamic quote tab
    fireEvent.click(screen.getByRole('tab', { name: /Dynamic Quote & Zone Resolution/i }));
    fireEvent.change(screen.getByLabelText(/Destination Country/i), { target: { value: 'NP' } });
    fireEvent.click(screen.getByRole('button', { name: 'Resolve Quotes' }));
    expect(await screen.findByText(/AGR-NP-1/)).toBeTruthy();
    expect(screen.getByText(/NPR 500\.00/)).toBeTruthy();

    // Carrier Rate Agreements tab: #ag-service-level defaults to '' (All Service Levels) and supports selecting '2'
    fireEvent.click(screen.getByRole('tab', { name: /Carrier Rate Agreements/i }));
    fireEvent.click(screen.getByRole('button', { name: 'New Rate Agreement' }));
    const serviceLevelSelect = screen.getByLabelText(/Service Level \(Optional\)/i) as HTMLSelectElement;
    expect(serviceLevelSelect.value).toBe('');
    fireEvent.change(serviceLevelSelect, { target: { value: '2' } });
    expect(serviceLevelSelect.value).toBe('2');
    const currencyInput = screen.getByLabelText(/Currency \*/i) as HTMLInputElement;
    fireEvent.change(currencyInput, { target: { value: 'usd' } });
    expect(currencyInput.value).toBe('USD');
    fireEvent.change(screen.getByLabelText(/UOM/i), { target: { value: 'KG' } });
    fireEvent.change(screen.getByLabelText(/Agreement Code/i), { target: { value: 'AGR-UI-2' } });
    fireEvent.change(screen.getByLabelText(/^Name \*/i), { target: { value: 'Express Agreement' } });
    fireEvent.change(screen.getByLabelText(/Base Rate \*/i), { target: { value: '25' } });
    expect(currencyInput.value).toBe('USD');
    fireEvent.click(screen.getByRole('button', { name: 'Create Agreement' }));
    expect(await screen.findByText('Carrier rate agreement AGR-UI-2 created.')).toBeTruthy();
    const agreePostCall = fetchSpy.mock.calls.find(
      ([u, i]) => String(u).endsWith('/api/v1/carrier-rate-agreements') && i?.method === 'POST',
    );
    expect(agreePostCall).toBeDefined();
    const agreeBody = JSON.parse(String((agreePostCall![1] as RequestInit).body));
    expect(agreeBody.carrierServiceLevel).toBe(2);
    expect(agreeBody.currency).toBe('USD');
  });

  it('preserves active input focus in Modal across parent rerenders with inline onClose and restores focus on Escape', async () => {
    const Wrapper: React.FC = () => {
      const [open, setOpen] = React.useState(false);
      const [curr, setCurr] = React.useState('USD');
      return (
        <div>
          <button type="button" onClick={() => setOpen(true)}>Open Modal</button>
          <Modal isOpen={open} onClose={() => setOpen(false)} title="Focus Lifecycle Test">
            <input id="modal-first" defaultValue="first" />
            <input id="modal-curr" value={curr} onChange={(e) => setCurr(e.target.value.toUpperCase())} />
          </Modal>
        </div>
      );
    };

    render(<Wrapper />);
    const trigger = screen.getByRole('button', { name: 'Open Modal' });
    trigger.focus();
    fireEvent.click(trigger);

    await new Promise((r) => setTimeout(r, 70));
    const currInput = document.getElementById('modal-curr') as HTMLInputElement;
    currInput.focus();
    expect(document.activeElement).toBe(currInput);

    // Trigger parent re-render (new inline onClose reference) while typing
    fireEvent.change(currInput, { target: { value: 'npr' } });
    await new Promise((r) => setTimeout(r, 70));
    expect(currInput.value).toBe('NPR');
    expect(document.activeElement).toBe(currInput);

    // Escape closes modal and restores previous focus to trigger
    fireEvent.keyDown(window, { key: 'Escape' });
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(trigger);
  });
});
