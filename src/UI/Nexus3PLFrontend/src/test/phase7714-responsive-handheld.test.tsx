import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import React from 'react';
import fs from 'node:fs';
import path from 'node:path';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { App } from '../App';
import { tokenManager } from '../services/apiClient';
import { UserType, UserStatus } from '../types/auth';

const staffProfile = {
  userId: 'resp-7714',
  email: 'ops@nexus3pl.local',
  firstName: 'Floor',
  lastName: 'Supervisor',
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

const frontendSrc = path.resolve(__dirname, '..');

describe('Phase 7.7.14: Responsive & Handheld Optimization', () => {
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

  it('enforces handheld 44px touch targets, tablet-landscape 212px sidebar, global focus-visible, and 16px RF inputs in production CSS', () => {
    const shellCss = fs.readFileSync(path.join(frontendSrc, 'components/layout/shell.css'), 'utf8');
    const baseCss = fs.readFileSync(path.join(frontendSrc, 'styles/base.css'), 'utf8');
    const opsCss = fs.readFileSync(path.join(frontendSrc, 'styles/warehouse-ops.css'), 'utf8');
    const dashCss = fs.readFileSync(path.join(frontendSrc, 'styles/dashboard.css'), 'utf8');

    // Tablet landscape rail
    expect(shellCss).toContain('width: 212px;');
    // Mobile 44px touch targets on shell controls & nav links
    expect(shellCss).toContain('.n3-nav-link');
    expect(shellCss).toContain('min-height: 44px;');
    expect(shellCss).toContain('touch-action: manipulation;');
    expect(shellCss).toContain('safe-area-inset-bottom');

    // Global focus-visible covers textarea, a, [role="tab"], [tabindex]
    expect(baseCss).toContain('textarea:focus-visible');
    expect(baseCss).toContain('[role="tab"]:focus-visible');
    expect(baseCss).toContain('[tabindex]:not([tabindex="-1"]):focus-visible');
    expect(baseCss).toContain('touch-action: manipulation;');
    expect(baseCss).toContain('calc(100vw - 16px)');

    // Warehouse ops handheld ergonomics
    expect(opsCss).toContain('font-size: 16px;');
    expect(opsCss).toContain('min-height: 48px;');
    expect(opsCss).toContain('.ops-page-subtitle');

    // Control Tower handheld button sizing
    expect(dashCss).toContain('.ct-refresh-btn');
    expect(dashCss).toContain('min-height: 44px;');
  });

  it('opens mobile navigation drawer via toggle button and closes cleanly on Escape', async () => {
    tokenManager.setTokens('resp-jwt', 'resp-ref');
    window.history.pushState({}, '', '/app');

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(staffProfile);
      if (url.includes('/api/v1/facilities')) {
        return okJson([
          { id: 'fac-ktm1', facilityCode: 'FAC-KTM1', name: 'Kathmandu Hub', countryCode: 'NP', timezone: 'Asia/Kathmandu', isActive: true },
        ]);
      }
      if (url.includes('/api/v1/schemas')) return okJson([]);
      return okJson({});
    });

    const { container } = render(<App />);

    await waitFor(() => {
      expect(container.querySelector('.n3-mobile-toggle')).toBeTruthy();
    });

    const toggle = container.querySelector('.n3-mobile-toggle') as HTMLButtonElement;
    const sidebar = container.querySelector('.n3-sidebar') as HTMLElement;
    expect(sidebar.className).not.toContain('is-mobile-open');

    fireEvent.click(toggle);
    await waitFor(() => {
      expect(sidebar.className).toContain('is-mobile-open');
    });

    expect(container.querySelectorAll('.n3-sidebar .n3-nav-link').length).toBeGreaterThan(0);

    fireEvent.keyDown(window, { key: 'Escape' });
    await waitFor(() => {
      expect(sidebar.className).not.toContain('is-mobile-open');
    });
  });
});
