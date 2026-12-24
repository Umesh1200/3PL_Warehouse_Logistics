import React, { useEffect, useMemo, useState } from 'react';
import { Sidebar } from './Sidebar';
import { Header } from './Header';
import { CommandPalette } from './CommandPalette';
import { buildNavigationSections, flattenAuthorizedNavItems } from './navigation';
import { useAuth } from '../../context/AuthContext';
import { useOptionalFacility } from '../../context/FacilityContext';
import { useRouter } from '../../context/RouterContext';
import { UserType, normalizeUserTypeStrict } from '../../types/auth';
import { buildSchemaScopeKey, schemaService } from '../../services/schemaService';
import { SchemaRegistryEntry } from '../../types/schema';
import './shell.css';

interface AppShellProps {
  children: React.ReactNode;
  pageTitle?: string;
  breadcrumb?: string;
}

export const AppShell: React.FC<AppShellProps> = ({ children, pageTitle, breadcrumb }) => {
  const { user, isSuperAdmin, hasPermission, hasAnyPermission } = useAuth();
  const activeFacility = useOptionalFacility()?.activeFacility ?? null;
  const { navigate } = useRouter();

  const [isMobileNavOpen, setIsMobileNavOpen] = useState(false);
  const [sidebarCollapsed, setSidebarCollapsed] = useState(false);
  const [paletteOpen, setPaletteOpen] = useState(false);
  const [registryState, setRegistryState] = useState<{ scopeKey: string; entries: SchemaRegistryEntry[] | null }>({
    scopeKey: '',
    entries: null,
  });

  const authScope = useMemo(
    () =>
      user?.userId
        ? {
            userId: user.userId,
            userType: user.userType,
            tenantId: user.tenantId,
            facilityId: activeFacility?.id ?? null,
            countryCode: activeFacility?.countryCode ?? null,
            roles: user.roles,
            permissions: user.permissions,
          }
        : undefined,
    [
      user?.userId,
      user?.userType,
      user?.tenantId,
      user?.roles,
      user?.permissions,
      activeFacility?.id,
      activeFacility?.countryCode,
    ],
  );

  const scopeKey = useMemo(() => buildSchemaScopeKey(authScope), [authScope]);
  const registryEntries = registryState.scopeKey === scopeKey ? registryState.entries : null;

  // Single shared registry load per scope (cached 60s by schemaService — resolves VQA-016 + P777-F02!)
  useEffect(() => {
    if (!user?.userId || normalizeUserTypeStrict(user.userType) === UserType.Driver) {
      setRegistryState({ scopeKey, entries: null });
      return;
    }
    const requestScope = scopeKey;
    let active = true;
    schemaService
      .getRegistry(authScope)
      .then((entries) => {
        if (active && requestScope === scopeKey) {
          setRegistryState({ scopeKey: requestScope, entries });
        }
      })
      .catch(() => {
        if (active && requestScope === scopeKey) {
          setRegistryState({ scopeKey: requestScope, entries: null });
        }
      });
    return () => {
      active = false;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [scopeKey]);

  // Clear user-scoped shell overlay state on account change
  useEffect(() => {
    setIsMobileNavOpen(false);
    setPaletteOpen(false);
  }, [user?.userId]);

  // Ctrl+K / Cmd+K global shortcut (does NOT hijack barcode scanner inputs)
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        const target = e.target as HTMLElement | null;
        if (target?.hasAttribute('data-barcode-input')) return;
        e.preventDefault();
        setPaletteOpen((prev) => !prev);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, []);

  // Sync document title per route (WCAG 2.4.2 Page Titled)
  useEffect(() => {
    document.title = pageTitle ? `${pageTitle} — Nexus3PL` : 'Nexus3PL — Operations Control Tower';
  }, [pageTitle]);

  const authorizedItems = useMemo(
    () =>
      flattenAuthorizedNavItems(buildNavigationSections(registryEntries), {
        user,
        isSuperAdmin,
        hasPermission,
        hasAnyPermission,
      }),
    [registryEntries, user, isSuperAdmin, hasPermission, hasAnyPermission],
  );

  return (
    <div className="n3-shell">
      <a href="#main-content" className="n3-skip-link" data-testid="skip-to-main-link">
        Skip to main content
      </a>
      <Sidebar
        isOpen={isMobileNavOpen}
        onClose={() => setIsMobileNavOpen(false)}
        collapsed={sidebarCollapsed}
        onToggleCollapse={() => setSidebarCollapsed((c) => !c)}
        registryEntries={registryEntries}
      />
      <div className="n3-shell-main">
        <Header
          onToggleNav={() => setIsMobileNavOpen((prev) => !prev)}
          onOpenCommandPalette={() => setPaletteOpen(true)}
        />
        <main id="main-content" tabIndex={-1} className="n3-content">
          {(pageTitle || breadcrumb) && (
            <div className="n3-page-head">
              {breadcrumb && <span className="n3-breadcrumb">{breadcrumb}</span>}
              {pageTitle && <h1 className="n3-page-title">{pageTitle}</h1>}
            </div>
          )}
          <div className="n3-content-body">{children}</div>
        </main>
      </div>

      <CommandPalette
        open={paletteOpen}
        onClose={() => setPaletteOpen(false)}
        items={authorizedItems}
        onNavigate={(to) => navigate(to)}
      />
    </div>
  );
};
