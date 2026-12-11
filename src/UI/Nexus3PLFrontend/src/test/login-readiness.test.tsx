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

describe('VS-F01: LoginPage Cold-Startup Backend Readiness Recovery', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('shows Backend Initializing banner on 502 and clears automatically once /api/v1/health/ready returns 200', async () => {
    let attempts = 0;
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => {
        attempts += 1;
        if (attempts === 1) {
          return new Response('Bad Gateway', { status: 502 });
        }
        return new Response(JSON.stringify({ status: 'ready' }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        });
      }),
    );

    renderLogin(vi.fn(), { enableReadinessProbe: true, readinessPollIntervalMs: 50 });

    expect(await screen.findByTestId('backend-initializing-banner')).toBeDefined();
    expect(screen.getByText(/Backend Initializing/i)).toBeDefined();

    await waitFor(() => {
      expect(screen.queryByTestId('backend-initializing-banner')).toBeNull();
    });
    expect(attempts).toBeGreaterThanOrEqual(2);
  });

  it('shows recoverable startup message instead of invalid credentials when sign-in hits 502 during initialization', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => new Response('Bad Gateway', { status: 502 })),
    );
    const loginMock = vi.fn().mockRejectedValue({ status: 502, message: 'Bad Gateway' });

    renderLogin(loginMock, { enableReadinessProbe: false });

    fireEvent.change(screen.getByLabelText(/Work Email/i), { target: { value: 'admin@3pllogistics.com' } });
    fireEvent.change(screen.getByLabelText(/Password/i), { target: { value: 'Admin123!' } });
    fireEvent.click(screen.getByRole('button', { name: /Sign In to Platform/i }));

    expect(await screen.findByText(/Backend API is still initializing/i)).toBeDefined();
    expect(screen.getByTestId('backend-initializing-banner')).toBeDefined();
  });
});
