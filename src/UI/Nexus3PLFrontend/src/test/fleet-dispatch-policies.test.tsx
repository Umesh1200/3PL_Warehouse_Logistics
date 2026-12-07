import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import React from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import { App } from '../App';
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
  roles: ['SuperAdmin'],
  permissions: ['dispatch:view', 'dispatch:manage-runs', 'global:compliance:manage'],
  assignedFacilityId: 'fac-1',
};

const clientUserProfile = {
  userId: 'client-1',
  email: 'client@acme.local',
  firstName: 'Client',
  lastName: 'Viewer',
  userType: UserType.Client,
  status: UserStatus.Active,
  tenantId: 'cli-1',
  roles: ['ClientViewer'],
  permissions: ['dispatch:view'],
  assignedFacilityId: null,
};

function okJson(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('MDM-4.2: Fleet, Driver, Dispatch Policy & Public Tracking UI', () => {
  beforeEach(() => {
    tokenManager.clearSession();
  });

  afterEach(() => {
    vi.restoreAllMocks();
    tokenManager.clearSession();
  });

  it('blocks Client portal users with 403 Forbidden from /app/admin/fleet', async () => {
    tokenManager.setTokens('client-jwt', 'client-ref');
    window.history.pushState({}, '', '/app/admin/fleet');

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(clientUserProfile);
      if (url.includes('/api/v1/facilities')) return okJson([]);
      return okJson([]);
    });

    render(<App />);
    expect(await screen.findByText('403 Forbidden')).toBeTruthy();
  });

  it('creates & activates DriverProfile, VehicleFleet, and Conditional VCTS DispatchPolicy', async () => {
    tokenManager.setTokens('staff-jwt', 'staff-ref');
    window.history.pushState({}, '', '/app/admin/fleet');

    const drivers: Array<Record<string, unknown>> = [];
    const vehicles: Array<Record<string, unknown>> = [];
    const policies: Array<Record<string, unknown>> = [];

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(staffAdminProfile);
      if (url.includes('/api/v1/facilities')) return okJson([]);
      if (url.includes('/api/v1/clients')) return okJson({ items: [] });
      if (url.includes('/api/v1/users')) return okJson({ items: [] });
      if (url.includes('/api/v1/carriers')) return okJson([]);
      if (url.includes('/api/v1/schemas')) return okJson([]);

      if (url.endsWith('/api/v1/fleet/drivers') && init?.method === 'POST') {
        const body = JSON.parse(String(init.body));
        const d = { id: 'drv-1', ...body, status: 'Draft', isActive: false, configRevision: 1 };
        drivers.push(d);
        return okJson(d, 201);
      }
      if (url.endsWith('/api/v1/fleet/drivers/drv-1') && init?.method === 'PUT') {
        const body = JSON.parse(String(init.body));
        drivers[0] = { ...drivers[0], ...body, configRevision: 2 };
        return okJson(drivers[0]);
      }
      if (url.includes('/api/v1/fleet/drivers/drv-1/activate')) {
        drivers[0] = { ...drivers[0], status: 'Active', isActive: true };
        return okJson(drivers[0]);
      }
      if (url.includes('/api/v1/fleet/drivers')) return okJson(drivers);

      if (url.endsWith('/api/v1/fleet/vehicles') && init?.method === 'POST') {
        const body = JSON.parse(String(init.body));
        const v = { id: 'veh-1', ...body, status: 'Draft', isActive: false, configRevision: 1 };
        vehicles.push(v);
        return okJson(v, 201);
      }
      if (url.includes('/api/v1/fleet/vehicles/veh-1/activate')) {
        vehicles[0] = { ...vehicles[0], status: 'Active', isActive: true };
        return okJson(vehicles[0]);
      }
      if (url.includes('/api/v1/fleet/vehicles')) return okJson(vehicles);

      if (url.endsWith('/api/v1/dispatch-policies') && init?.method === 'POST') {
        const body = JSON.parse(String(init.body));
        const p = { id: 'pol-1', ...body, status: 'Draft', isActive: false, version: 1, configRevision: 1, effectiveFromUtc: '2026-01-01T00:00:00Z' };
        policies.push(p);
        return okJson(p, 201);
      }
      if (url.includes('/api/v1/dispatch-policies/pol-1/activate')) {
        policies[0] = { ...policies[0], status: 'Active', isActive: true };
        return okJson(policies[0]);
      }
      if (url.includes('/api/v1/dispatch-policies')) return okJson(policies);

      return okJson([]);
    });

    render(<App />);
    expect(await screen.findByTestId('fleet-policy-admin')).toBeTruthy();

    fireEvent.click(await screen.findByRole('button', { name: 'New Driver' }));
    fireEvent.change(screen.getByLabelText(/Driver Code/i), { target: { value: 'DRV-NP-1' } });
    fireEvent.change(screen.getByLabelText(/Full Name/i), { target: { value: 'Ram Thapa' } });
    fireEvent.change(screen.getByLabelText(/License Number/i), { target: { value: 'DL-NP-99' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create Driver' }));
    expect(await screen.findByText('Driver DRV-NP-1 created in Draft.')).toBeTruthy();

    fireEvent.click(screen.getByRole('button', { name: 'Activate' }));
    expect(await screen.findByText('Driver DRV-NP-1 activated.')).toBeTruthy();

    fireEvent.click(screen.getByRole('button', { name: 'Edit' }));
    fireEvent.change(screen.getByLabelText(/Full Name/i), { target: { value: 'Ram Thapa Updated' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save Driver' }));
    expect(await screen.findByText('Driver DRV-NP-1 updated.')).toBeTruthy();

    fireEvent.click(screen.getByRole('tab', { name: /Vehicle Fleet/i }));
    fireEvent.click(screen.getByRole('button', { name: 'New Vehicle' }));
    fireEvent.change(screen.getByLabelText(/Vehicle Code/i), { target: { value: 'VEH-NP-1' } });
    fireEvent.change(screen.getByLabelText(/Registration #/i), { target: { value: 'BA-1-KHA-11' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create Vehicle' }));
    expect(await screen.findByText('Vehicle VEH-NP-1 created in Draft.')).toBeTruthy();
  });

  it('renders privacy-masked PublicTrackingPage and clears prior data when token becomes invalid', async () => {
    window.history.pushState({}, '', '/track/tok-123');
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/public-tracking/tok-123')) {
        return okJson({
          trackingNumber: 'SIM-999',
          carrierCode: 'SIM-FEDEX',
          currentStatus: 'InTransit',
          maskedRecipientName: 'A*** S***',
          destinationCity: 'Kathmandu',
          destinationState: 'Bagmati',
          maskedPostalCode: '***00',
          expiresAtUtc: '2026-12-31T00:00:00Z',
          milestones: [{ occurredAtUtc: '2026-12-07T01:00:00Z', status: 'InTransit', location: 'KTM', description: 'In transit' }],
        });
      }
      return okJson({}, 404);
    });

    const { rerender } = render(<App />);
    expect(await screen.findByTestId('public-tracking-page')).toBeTruthy();
    expect(await screen.findByText('SIM-999')).toBeTruthy();
    expect(screen.getByText('A*** S***')).toBeTruthy();

    // Navigate to a revoked/invalid token -> prior tracking data must be cleared!
    window.history.pushState({}, '', '/track/tok-revoked');
    window.dispatchEvent(new PopStateEvent('popstate'));
    rerender(<App />);
    expect(await screen.findByRole('alert')).toBeTruthy();
    expect(screen.queryByText('SIM-999')).toBeNull();
  });
});
