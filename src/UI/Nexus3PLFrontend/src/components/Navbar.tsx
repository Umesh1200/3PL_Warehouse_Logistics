import React from 'react';
import { BrandLogo } from './ui';
import { useRouter } from '../context/RouterContext';

interface NavbarProps {
  onSignInClick?: () => void;
}

export const Navbar: React.FC<NavbarProps> = ({ onSignInClick }) => {
  let navigate: ((to: string) => void) | undefined;
  try {
    const router = useRouter();
    navigate = router.navigate;
  } catch (_) {
    // If rendered outside RouterProvider in isolated unit test
  }

  const handleSignIn = (e: React.MouseEvent) => {
    e.preventDefault();
    if (navigate) {
      navigate('/login');
    } else if (typeof window !== 'undefined') {
      window.location.pathname = '/login';
    }
  };

  return (
    <header className="navbar-wrapper">
      <div className="container navbar-inner">
        <div className="brand-lockup">
          <BrandLogo variant="light" size={32} subtitle="ENTERPRISE WMS & LOGISTICS" imgAlt="Nexus3PL Logo" />
        </div>

        <nav className="nav-links" aria-label="Main Navigation">
          <a href="#tracking" className="nav-link">Live Tracking</a>
          <a href="#capabilities" className="nav-link">Capabilities</a>
          <a href="#architecture" className="nav-link">Architecture</a>
          <a href="#metrics" className="nav-link">Performance</a>
        </nav>

        <div className="nav-actions">
          <span className="badge badge-info status-pill">
            <span className="pulse-dot"></span> .NET 10 API
          </span>
          <a
            href="/login"
            className="btn btn-secondary btn-signin-nav"
            onClick={handleSignIn}
            aria-label="Sign In to Portal"
          >
            Sign In
          </a>
          <button 
            type="button" 
            className="btn btn-primary"
            onClick={onSignInClick}
            aria-label="Launch Portal — Open Enterprise Portal"
          >
            Launch Portal &rarr;
          </button>
        </div>
      </div>

      <style>{`
        .navbar-wrapper {
          background: rgba(255, 255, 255, 0.95);
          backdrop-filter: blur(8px);
          border-bottom: 1px solid var(--border-subtle);
          position: sticky;
          top: 0;
          z-index: 100;
        }
        .navbar-inner {
          display: flex;
          align-items: center;
          justify-content: space-between;
          height: 72px;
        }
        .brand-logo {
          height: 38px;
          display: block;
        }
        .nav-links {
          display: flex;
          gap: 28px;
        }
        .nav-link {
          display: inline-flex;
          align-items: center;
          min-height: 36px;
          color: var(--text-muted);
          font-weight: 550;
          font-size: 13.5px;
          text-decoration: none;
          transition: color var(--transition-fast);
        }
        .nav-link:hover {
          color: var(--brand-primary);
        }
        .nav-actions {
          display: flex;
          align-items: center;
          gap: 16px;
        }
        .status-pill {
          font-size: 11px;
          padding: 4px 10px;
        }
        .pulse-dot {
          display: inline-block;
          width: 6px;
          height: 6px;
          border-radius: 50%;
          background: #0284c7;
          box-shadow: 0 0 0 2px rgba(2, 132, 199, 0.2);
        }
        @media (max-width: 768px) {
          .nav-links { display: none; }
        }
        @media (max-width: 480px) {
          .status-pill { display: none; }
          .brand-logo { height: 28px; }
          .btn-primary { padding: 7px 12px; font-size: 12px; }
          .navbar-inner { height: 60px; }
        }
      `}</style>
    </header>
  );
};
