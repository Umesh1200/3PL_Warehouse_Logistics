import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import React from 'react';
import fs from 'node:fs';
import path from 'node:path';
import { render, screen, waitFor } from '@testing-library/react';
import { App } from '../App';
import { RouterProvider } from '../context/RouterContext';
import { PublicTrackingPage } from '../pages/transportation/PublicTrackingPage';
import { dispatchFleetOpsApi } from '../services/fleetApi';
import { tokenManager } from '../services/apiClient';
import { UserType, UserStatus } from '../types/auth';

const staffProfile = {
  userId: 'a11y-7715',
  email: 'ops@nexus3pl.local',
  firstName: 'Ops',
  lastName: 'Admin',
  userType: UserType.Staff,
  status: UserStatus.Active,
  tenantId: null,
  companyName: null,
  roles: ['OperationsDirector'],
  permissions: ['facilities:view', 'inbound:view', 'inventory:view'],
};

function okJson(data: unknown, status = 200): Response {
  return { ok: true, status, json: async () => data } as Response;
}

const frontendRoot = path.resolve(__dirname, '../..');
const frontendSrc = path.resolve(__dirname, '..');

describe('Phase 7.7.15: Accessibility & Performance', () => {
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

  it('configures Vite watcher exclusions for Visual QA artifacts and manual vendor chunk splitting', () => {
    const viteConfig = fs.readFileSync(path.join(frontendRoot, 'vite.config.ts'), 'utf8');
    expect(viteConfig).toContain('visual-qa-results/**');
    expect(viteConfig).toContain('playwright-report/**');
    expect(viteConfig).toContain('test-results/**');
    expect(viteConfig).toContain('manualChunks');
    expect(viteConfig).toContain("'vendor-react'");
    expect(viteConfig).toContain("'vendor-radix'");
    expect(viteConfig).toContain("'vendor-lucide'");
  });

  it('uses React.lazy route-level code splitting and Suspense fallback in App.tsx', () => {
    const appSource = fs.readFileSync(path.join(frontendSrc, 'App.tsx'), 'utf8');
    expect(appSource).toContain('React.lazy');
    expect(appSource).toContain('<React.Suspense');
    expect(appSource).toContain('route-loading-fallback');
    expect(appSource).toContain("import('./pages/billing/BillingWorkbenchPage')");
    expect(appSource).toContain("import('./pages/analytics/SlottingIntelligencePage')");
    expect(appSource).toContain("import('./pages/inbound/ReceivingPage')");
    expect(appSource).toContain("import('./pages/outbound/OutboundOrdersPage')");
  });

  it('renders skip-to-main-content link, labeled nav, main landmark target, and dynamic document.title in AppShell', async () => {
    tokenManager.setTokens('a11y-jwt', 'a11y-ref');
    window.history.pushState({}, '', '/app');

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(staffProfile);
      if (url.includes('/api/v1/facilities')) {
        return okJson([
          {
            id: 'fac-ktm1',
            facilityCode: 'FAC-KTM1',
            name: 'Kathmandu Hub',
            countryCode: 'NP',
            timezone: 'Asia/Kathmandu',
            isActive: true,
          },
        ]);
      }
      if (url.includes('/api/v1/schemas')) return okJson([]);
      return okJson({});
    });

    const { container } = render(<App />);

    const skipLink = await screen.findByTestId('skip-to-main-link');
    expect(skipLink.getAttribute('href')).toBe('#main-content');
    expect(skipLink.textContent?.trim()).toBe('Skip to main content');

    const mainEl = container.querySelector('main#main-content');
    expect(mainEl).toBeTruthy();
    expect(mainEl?.getAttribute('tabindex')).toBe('-1');

    const primaryNav = container.querySelector('nav.n3-nav-scroll');
    expect(primaryNav?.getAttribute('aria-label')).toBe('Primary navigation');

    await waitFor(() => {
      expect(document.title).toContain('Control Tower');
      expect(document.title).toContain('Nexus3PL');
    });
  });

  it('renders skip link and #main-content landmark on LandingPage', () => {
    window.history.pushState({}, '', '/');
    const { container } = render(<App />);

    const skipLink = container.querySelector('a.n3-skip-link');
    expect(skipLink?.getAttribute('href')).toBe('#main-content');
    expect(container.querySelector('main#main-content')).toBeTruthy();
    expect(document.title).toContain('Nexus3PL');
  });

  it('renders semantic main, h1, and h2 hierarchy on PublicTrackingPage', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async () =>
      okJson({
        trackingNumber: 'TRK-DEMO-001',
        carrierCode: 'DHL',
        currentStatus: 'InTransit',
        maskedRecipientName: 'A*** S***',
        destinationCity: 'Kathmandu',
        destinationState: 'Bagmati',
        maskedPostalCode: '446**',
        expiresAtUtc: '2026-12-31T23:59:59Z',
        milestones: [
          {
            occurredAtUtc: '2026-12-24T08:00:00Z',
            status: 'InTransit',
            location: 'Kathmandu Hub',
            description: 'Departed sorting facility',
          },
        ],
      }),
    );

    const { container } = render(
      <RouterProvider initialPath="/track/TRK-DEMO-001">
        <PublicTrackingPage token="TRK-DEMO-001" />
      </RouterProvider>,
    );

    const mainEl = container.querySelector('main#main-content');
    expect(mainEl).toBeTruthy();

    await waitFor(() => {
      expect(screen.getByRole('heading', { level: 1, name: 'Public Shipment Tracking' })).toBeTruthy();
      expect(screen.getByRole('heading', { level: 2, name: 'Milestones' })).toBeTruthy();
    });
    expect(container.querySelectorAll('h1').length).toBe(1);
    expect(container.querySelector('h4')).toBeNull();
  });

  it('maps raw RFC 9110 ProblemDetails 404 JSON in resolvePublicTracking to a user-friendly message (VQA-005)', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue({
      ok: false,
      status: 404,
      text: async () =>
        JSON.stringify({
          type: 'https://tools.ietf.org/html/rfc9110#section-15.5.5',
          title: 'Not Found',
          status: 404,
          traceId: '00-deadbeef',
        }),
    } as Response);

    await expect(dispatchFleetOpsApi.resolvePublicTracking('nonexistent-token')).rejects.toThrow(
      /invalid, expired, or has been revoked/i,
    );
  });
});
