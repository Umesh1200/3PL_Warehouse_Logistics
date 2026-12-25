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
    fireEvent.change(screen.getByLabelText(/^Password$/i), { target: { value: 'Admin123!' } });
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

  it('shows unreachable port 5000 guidance after 8 failed dev probes and clears when ready', async () => {
    let calls = 0;
    let shouldRecover = false;
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => {
        calls += 1;
        if (shouldRecover) {
          return new Response(JSON.stringify({ status: 'ready' }), {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
          });
        }
        return new Response(JSON.stringify({ status: 'unavailable' }), {
          status: 503,
          headers: { 'Content-Type': 'application/json' },
        });
      }),
    );

    renderLogin(vi.fn(), { enableReadinessProbe: true, readinessPollIntervalMs: 15 });

    const banner = await screen.findByTestId('backend-initializing-banner');
    await waitFor(
      () => {
        expect(banner.textContent).toMatch(/Backend not reachable on port 5000/i);
        expect(banner.textContent).toMatch(/Nexus 3PL — Full Stack/i);
      },
      { timeout: 3000 },
    );
    expect(calls).toBeGreaterThanOrEqual(8);

    shouldRecover = true;
    await waitFor(
      () => {
        expect(screen.queryByTestId('backend-initializing-banner')).toBeNull();
      },
      { timeout: 3000 },
    );
  });
});

describe('P761-F06: Development Login Shortcuts & Auth Error Handling', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('populates only real backend-seeded emails without embedding passwords or stale .local accounts', () => {
    renderLogin(vi.fn(), { enableReadinessProbe: false });

    const shortcuts = screen.getByTestId('dev-login-shortcuts');
    expect(shortcuts.textContent).not.toMatch(/superadmin@3pl\.local|ops@3pl\.local|client@tenant\.local/i);

    fireEvent.click(screen.getByTestId('dev-login-superadmin'));
    expect((screen.getByLabelText(/Work Email/i) as HTMLInputElement).value).toBe('admin@3pllogistics.com');
    expect((screen.getByLabelText(/^Password$/i) as HTMLInputElement).value).toBe('');

    fireEvent.click(screen.getByTestId('dev-login-clientadmin'));
    expect((screen.getByLabelText(/Work Email/i) as HTMLInputElement).value).toBe('client.admin@apexretail.com');
    expect((screen.getByLabelText(/^Password$/i) as HTMLInputElement).value).toBe('');
  });

  it('distinguishes HTTP 401 invalid credentials from API unavailability and keeps the form usable', async () => {
    const loginMock = vi.fn().mockRejectedValue({
      status: 401,
      data: { detail: 'Invalid email or password.' },
      message: 'Unauthorized',
    });

    renderLogin(loginMock, { enableReadinessProbe: false });

    fireEvent.change(screen.getByLabelText(/Work Email/i), { target: { value: 'admin@3pllogistics.com' } });
    fireEvent.change(screen.getByLabelText(/^Password$/i), { target: { value: 'WrongPass!' } });
    fireEvent.click(screen.getByRole('button', { name: /Sign In to Platform/i }));

    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toMatch(/Invalid email or password\./i);
    expect(screen.queryByTestId('backend-initializing-banner')).toBeNull();
    expect((screen.getByRole('button', { name: /Sign In to Platform/i }) as HTMLButtonElement).disabled).toBe(false);
  });

  it('toggles password visibility accessibly without losing focus or input value', () => {
    renderLogin(vi.fn(), { enableReadinessProbe: false });

    const pwInput = screen.getByLabelText(/^Password$/i) as HTMLInputElement;
    fireEvent.change(pwInput, { target: { value: 'SecretValue!' } });
    expect(pwInput.type).toBe('password');

    const toggleBtn = screen.getByRole('button', { name: /Show password/i });
    fireEvent.click(toggleBtn);
    expect(pwInput.type).toBe('text');
    expect(pwInput.value).toBe('SecretValue!');

    const hideBtn = screen.getByRole('button', { name: /Hide password/i });
    fireEvent.click(hideBtn);
    expect(pwInput.type).toBe('password');
  });

  it('blocks empty submission with alert and supports keyboard form submit with loading state', async () => {
    let resolveLogin: () => void = () => {};
    const loginMock = vi.fn().mockImplementation(
      () =>
        new Promise<void>((resolve) => {
          resolveLogin = resolve;
        }),
    );

    renderLogin(loginMock, { enableReadinessProbe: false });

    fireEvent.click(screen.getByRole('button', { name: /Sign In to Platform/i }));
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toMatch(/enter both your work email and password/i);
    expect(loginMock).not.toHaveBeenCalled();

    const emailInput = screen.getByLabelText(/Work Email/i);
    const pwInput = screen.getByLabelText(/^Password$/i);
    fireEvent.change(emailInput, { target: { value: 'ops@example.com' } });
    fireEvent.change(pwInput, { target: { value: 'ValidPass1!' } });
    fireEvent.submit(pwInput.closest('form')!);

    const busyBtn = await screen.findByRole('button', { name: /Authenticating/i });
    expect((busyBtn as HTMLButtonElement).disabled).toBe(true);
    expect(loginMock).toHaveBeenCalledWith({ email: 'ops@example.com', password: 'ValidPass1!' });

    resolveLogin();
    await waitFor(() => {
      expect(screen.getByRole('button', { name: /Sign In to Platform/i })).toBeDefined();
    });
  });
});
