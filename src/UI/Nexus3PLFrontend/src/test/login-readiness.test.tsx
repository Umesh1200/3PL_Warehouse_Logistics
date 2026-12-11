import { describe, it, expect, vi, afterEach } from 'vitest';
import { render, screen, waitFor, fireEvent } from '@testing-library/react';
import { LoginPage } from '../pages/auth/LoginPage';
import { AuthContext } from '../context/AuthContext';
import { RouterProvider } from '../context/RouterContext';

function renderLogin(loginMock: any, props?: { enableReadinessProbe?: boolean; readinessPollIntervalMs?: number }) {
  const authValue: any = {
    user: null,
    isAuthenticated: false,
    isLoading: false,
    isStaff: false,
    isClient: false,
    isDriver: false,
    isSuperAdmin: false,
    login: loginMock,
    logout: vi.fn(),
    hasPermission: () => false,
    hasAnyPermission: () => false,
    hasRole: () => false,
  };

  return render(
    <RouterProvider>
      <AuthContext.Provider value={authValue}>
        <LoginPage {...props} />
      </AuthContext.Provider>
    </RouterProvider>,
  );
}

describe('VS-F01-R01: Authoritative Readiness & Recoverable Login State', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('rejects 401, 403, 404, 503 and malformed payloads, then clears banner only on HTTP 200 {"status":"ready"}', async () => {
    const responses = [
      new Response('Unauthorized', { status: 401 }),
      new Response('Forbidden', { status: 403 }),
      new Response('Not Found', { status: 404 }),
      new Response(JSON.stringify({ status: 'unavailable', reason: 'DATABASE_INITIALIZATION_FAILED' }), {
        status: 503,
        headers: { 'Content-Type': 'application/json' },
      }),
      new Response('not-valid-json', { status: 200 }),
      new Response(JSON.stringify({ status: 'initializing' }), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      }),
      new Response(JSON.stringify({ status: 'ready' }), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      }),
    ];
    let idx = 0;
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => responses[Math.min(idx++, responses.length - 1)]),
    );

    renderLogin(vi.fn(), { enableReadinessProbe: true, readinessPollIntervalMs: 25 });

    expect(await screen.findByTestId('backend-initializing-banner')).toBeDefined();

    await waitFor(
      () => {
        expect(screen.queryByTestId('backend-initializing-banner')).toBeNull();
      },
      { timeout: 3000 },
    );
    expect(idx).toBe(responses.length);
  });

  it('resumes automatic polling after an earlier ready probe when login hits 503, and clears stale startup error upon recovery', async () => {
    let phase: 'initial_ready' | 'down' | 'recovered' = 'initial_ready';
    let downPolls = 0;
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => {
        if (phase === 'initial_ready') {
          return new Response(JSON.stringify({ status: 'ready' }), {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
          });
        }
        if (phase === 'down') {
          downPolls += 1;
          if (downPolls >= 2) {
            phase = 'recovered';
          }
          return new Response(JSON.stringify({ status: 'unavailable' }), {
            status: 503,
            headers: { 'Content-Type': 'application/json' },
          });
        }
        return new Response(JSON.stringify({ status: 'ready' }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        });
      }),
    );

    const loginMock = vi.fn().mockImplementation(async () => {
      phase = 'down';
      throw { status: 503, message: 'Service Unavailable' };
    });

    renderLogin(loginMock, { enableReadinessProbe: true, readinessPollIntervalMs: 30 });

    // Initial readiness succeeds; banner is absent
    await waitFor(() => {
      expect(screen.queryByTestId('backend-initializing-banner')).toBeNull();
    });

    // User submits login while backend restarts (503)
    fireEvent.change(screen.getByLabelText(/Work Email/i), { target: { value: 'admin@3pllogistics.com' } });
    fireEvent.change(screen.getByLabelText(/Password/i), { target: { value: 'Admin123!' } });
    fireEvent.click(screen.getByRole('button', { name: /Sign In to Platform/i }));

    // Banner and transient startup error both appear
    expect(await screen.findByTestId('backend-initializing-banner')).toBeDefined();
    expect(screen.getByRole('alert').textContent).toMatch(/initializing|temporarily unavailable/i);

    // Automatic polling resumes, backend recovers, and BOTH banner & stale startup error clear automatically
    await waitFor(
      () => {
        expect(screen.queryByTestId('backend-initializing-banner')).toBeNull();
        expect(screen.queryByRole('alert')).toBeNull();
      },
      { timeout: 3000 },
    );
  });
});
