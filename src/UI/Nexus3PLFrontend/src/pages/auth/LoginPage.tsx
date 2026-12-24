import React, { useState } from 'react';
import { AlertCircle, AlertTriangle, ArrowLeft } from 'lucide-react';
import { useAuth } from '../../context/AuthContext';
import { useRouter, Link } from '../../context/RouterContext';
import logoMark from '../../assets/logo-mark.svg';
import { DEV_LOGIN_ACCOUNTS, isDevQuickFillEnabled } from '../../config/devLoginAccounts';
import { Button, PasswordInput, TextInput } from '../../components/ui';
import './login.css';

interface LoginPageProps {
  /** Override automatic dev-mode readiness probe (used in unit tests). */
  enableReadinessProbe?: boolean;
  /** Override polling interval in ms (used in unit tests). */
  readinessPollIntervalMs?: number;
}

export const LoginPage: React.FC<LoginPageProps> = ({
  enableReadinessProbe,
  readinessPollIntervalMs = 2500,
}) => {
  const { login, isAuthenticated } = useAuth();
  const { navigate, queryParams } = useRouter();

  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [, setErrorIsTransientStartup] = useState(false);
  const [backendStatus, setBackendStatus] = useState<'ready' | 'initializing'>('ready');
  const [retryCount, setRetryCount] = useState(0);

  const passwordInputRef = React.useRef<HTMLInputElement>(null);
  const isDevMode = Boolean(import.meta.env.DEV);
  const isExpired = queryParams.get('expired') === 'true';
  const redirectTarget = queryParams.get('redirect') || '/app/dashboard';
  const showDevQuickFill = isDevQuickFillEnabled();
  const shouldProbeReadiness =
    enableReadinessProbe !== undefined
      ? enableReadinessProbe
      : Boolean(import.meta.env.DEV && import.meta.env.MODE !== 'test');
  const [isPollingReadiness, setIsPollingReadiness] = useState<boolean>(shouldProbeReadiness);

  const checkBackendReadiness = React.useCallback(async (signal?: AbortSignal): Promise<boolean> => {
    try {
      const resp = await fetch('/api/v1/health/ready', { method: 'GET', cache: 'no-store', signal });
      if (resp.status !== 200) {
        setBackendStatus('initializing');
        return false;
      }
      const data = await resp.json().catch(() => null);
      if (data && typeof data === 'object' && typeof data.status === 'string' && data.status.toLowerCase() === 'ready') {
        setBackendStatus('ready');
        setIsPollingReadiness(false);
        setRetryCount(0);
        setErrorIsTransientStartup((wasTransient) => {
          if (wasTransient) {
            setErrorMessage(null);
          }
          return false;
        });
        return true;
      }
      setBackendStatus('initializing');
      return false;
    } catch {
      if (!signal?.aborted) {
        setBackendStatus('initializing');
      }
      return false;
    }
  }, []);

  React.useEffect(() => {
    if (!isPollingReadiness) return;
    const controller = new AbortController();
    let timerId: ReturnType<typeof setTimeout> | null = null;
    let active = true;

    const poll = async () => {
      const ready = await checkBackendReadiness(controller.signal);
      if (!ready && active && !controller.signal.aborted) {
        setRetryCount((c) => c + 1);
        timerId = setTimeout(poll, readinessPollIntervalMs);
      }
    };

    void poll();
    return () => {
      active = false;
      controller.abort();
      if (timerId) clearTimeout(timerId);
    };
  }, [isPollingReadiness, readinessPollIntervalMs, checkBackendReadiness]);

  // If already authenticated, redirect
  React.useEffect(() => {
    if (isAuthenticated) {
      navigate(redirectTarget, { replace: true });
    }
  }, [isAuthenticated, navigate, redirectTarget]);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!email.trim() || !password.trim()) {
      setErrorMessage('Please enter both your work email and password.');
      return;
    }

    setIsSubmitting(true);
    setErrorMessage(null);
    setErrorIsTransientStartup(false);

    try {
      await login({ email: email.trim(), password });
      setBackendStatus('ready');
      setIsPollingReadiness(false);
      navigate(redirectTarget, { replace: true });
    } catch (err: any) {
      const status = typeof err?.status === 'number' ? err.status : 0;
      const isTransientStartup =
        status === 502 ||
        status === 503 ||
        status === 504 ||
        (status === 0 && /fetch|network|refused|unavailable/i.test(String(err?.message || '')));
      if (isTransientStartup) {
        setBackendStatus('initializing');
        setErrorIsTransientStartup(true);
        setErrorMessage(
          isDevMode
            ? 'Backend API is still initializing (starting local services, migrations, and seed data). Wait for the ready status above and click Sign In again.'
            : 'The authentication service is temporarily unavailable. Please wait a moment and try again.'
        );
        setIsPollingReadiness(true);
      } else {
        setErrorIsTransientStartup(false);
        setErrorMessage(
          err?.data?.detail || err?.message || 'Invalid enterprise credentials. Please check your credentials.'
        );
      }
    } finally {
      setIsSubmitting(false);
    }
  };

  const fillDevAccountEmail = (devEmail: string) => {
    setEmail(devEmail);
    setPassword('');
    setErrorMessage(null);
    setErrorIsTransientStartup(false);
    passwordInputRef.current?.focus();
  };

  return (
    <div className="n3-login-shell">
      <aside className="n3-login-brand" aria-label="Nexus3PL Platform Overview">
        <Link to="/" className="n3-login-mark" aria-label="Return to Nexus3PL homepage">
          <img src={logoMark} alt="" className="n3-login-mark-icon" aria-hidden="true" />
          <div className="n3-login-mark-text">
            <span className="n3-login-mark-name">
              Nexus<span className="n3-login-mark-accent">3PL</span>
            </span>
            <span className="n3-login-mark-sub">Enterprise WMS &amp; Logistics</span>
          </div>
        </Link>

        <div className="n3-login-copy">
          <h2>Precision control across facilities, tenants, and carriers.</h2>
          <p>
            Unified inbound receiving, inventory governance, outbound fulfillment, dispatch, and
            multi-country financial intelligence.
          </p>
        </div>

        <div className="n3-login-meta">
          <span>Multi-facility</span>
          <span aria-hidden="true">·</span>
          <span>Multi-tenant</span>
          <span aria-hidden="true">·</span>
          <span>Role-scoped access</span>
        </div>
      </aside>

      <main className="n3-login-main">
        <div className="n3-login-card">
          <div className="n3-login-header">
            <Link to="/" className="n3-login-mobile-brand" aria-label="Return to Nexus3PL homepage">
              <img src={logoMark} alt="" className="n3-login-mark-icon" aria-hidden="true" />
              <div className="n3-login-mark-text">
                <span className="n3-login-mobile-brand-name">
                  Nexus<span className="n3-login-mobile-brand-accent">3PL</span>
                </span>
                <span className="n3-login-mobile-brand-sub">Enterprise WMS &amp; Logistics</span>
              </div>
            </Link>
            <h1 className="n3-login-title">Operations Portal Sign In</h1>
            <p className="n3-login-subtitle">
              Authorized access to multi-tenant warehouse, transportation, and administrative workflows.
            </p>
          </div>

          {(backendStatus === 'initializing' || isExpired || errorMessage) && (
            <div className="n3-login-alerts">
              {backendStatus === 'initializing' && (
                <div
                  className="n3-login-alert is-warning"
                  role="status"
                  data-testid="backend-initializing-banner"
                >
                  <AlertTriangle size={16} className="n3-login-alert-ico" aria-hidden="true" />
                  <div className="n3-login-alert-body">
                    <div>
                      <strong>{isDevMode ? 'Backend initializing:' : 'Service initializing:'}</strong>{' '}
                      {isDevMode
                        ? 'Starting local PostgreSQL/Redis, applying pending migrations, and seeding data.'
                        : 'The platform is completing startup.'}{' '}
                      Retrying automatically{retryCount > 0 ? ` (attempt ${retryCount})` : ''}…
                    </div>
                    <Button
                      type="button"
                      variant="secondary"
                      size="sm"
                      className="n3-login-retry"
                      onClick={() => void checkBackendReadiness()}
                    >
                      Retry Now
                    </Button>
                  </div>
                </div>
              )}

              {isExpired && (
                <div className="n3-login-alert is-warning" role="alert">
                  <AlertTriangle size={16} className="n3-login-alert-ico" aria-hidden="true" />
                  <div className="n3-login-alert-body">
                    <div>
                      <strong>Session expired:</strong> Your security token has expired. Please sign in again.
                    </div>
                  </div>
                </div>
              )}

              {errorMessage && (
                <div className="n3-login-alert is-danger" role="alert">
                  <AlertCircle size={16} className="n3-login-alert-ico" aria-hidden="true" />
                  <div className="n3-login-alert-body">
                    <div>
                      <strong>Sign in failed:</strong> {errorMessage}
                    </div>
                  </div>
                </div>
              )}
            </div>
          )}

          <form onSubmit={handleSubmit} className="n3-login-form" noValidate>
            <div className="n3-login-field">
              <label htmlFor="login-email" className="n3-login-label">
                Work Email
              </label>
              <TextInput
                id="login-email"
                type="email"
                placeholder="name@company.com"
                value={email}
                onChange={(e) => setEmail(e.target.value)}
                autoComplete="email"
                required
                disabled={isSubmitting}
              />
            </div>

            <div className="n3-login-field">
              <label htmlFor="login-password" className="n3-login-label">
                Password
              </label>
              <PasswordInput
                ref={passwordInputRef}
                id="login-password"
                placeholder="Enter your security password"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
                autoComplete="current-password"
                required
                disabled={isSubmitting}
              />
            </div>

            <Button
              type="submit"
              variant="primary"
              className="n3-login-submit"
              disabled={isSubmitting}
              aria-busy={isSubmitting}
            >
              {isSubmitting ? 'Authenticating…' : 'Sign In to Platform'}
            </Button>
          </form>

          {/* Static import.meta.env.DEV guard guarantees Vite dead-code-eliminates dev shortcuts from production dist/ */}
          {import.meta.env.DEV && showDevQuickFill && (
            <div className="n3-login-dev" data-testid="dev-login-shortcuts">
              <div className="n3-login-dev-head">
                <span className="n3-login-dev-badge">Dev account shortcuts</span>
                <p className="n3-login-dev-note">
                  Populates seeded dev email only. Passwords are never embedded in the frontend; obtain local dev
                  passwords from <code>DbInitializer.cs</code>.
                </p>
              </div>
              <div className="n3-login-dev-list">
                {DEV_LOGIN_ACCOUNTS.map((account) => (
                  <button
                    key={account.id}
                    type="button"
                    className="n3-login-dev-btn"
                    data-testid={`dev-login-${account.id}`}
                    onClick={() => fillDevAccountEmail(account.email)}
                  >
                    {account.label} — {account.email}
                  </button>
                ))}
              </div>
            </div>
          )}

          <div className="n3-login-footer">
            <Link to="/" className="n3-login-back">
              <ArrowLeft size={14} aria-hidden="true" />
              <span>Back to Public Tracking &amp; Platform Overview</span>
            </Link>
          </div>
        </div>
      </main>
    </div>
  );
};
