import React, { useEffect, useMemo, useRef, useState } from 'react';
import { ChevronDown, ChevronRight, PanelLeftClose, PanelLeftOpen, Search, X } from 'lucide-react';
import { useAuth } from '../../context/AuthContext';
import { useOptionalFacility } from '../../context/FacilityContext';
import { useRouter, Link } from '../../context/RouterContext';
import { UserType, normalizeUserTypeStrict } from '../../types/auth';
import { buildSchemaScopeKey, schemaService } from '../../services/schemaService';
import { SchemaRegistryEntry } from '../../types/schema';
import logoMark from '../../assets/logo-mark.svg';
import { AppIcon } from '../common/AppIcon';
import {
  buildNavigationSections,
  findActiveNavPath,
  isNavItemVisible,
  isRouteActive,
  NavSection,
} from './navigation';

export interface SidebarProps {
  isOpen?: boolean;
  onClose?: () => void;
  collapsed?: boolean;
  onToggleCollapse?: () => void;
  registryEntries?: SchemaRegistryEntry[] | null;
}

export const Sidebar: React.FC<SidebarProps> = ({
  isOpen = false,
  onClose,
  collapsed = false,
  onToggleCollapse,
  registryEntries: externalRegistry,
}) => {
  const { hasPermission, hasAnyPermission, isSuperAdmin, user } = useAuth();
  const activeFacility = useOptionalFacility()?.activeFacility ?? null;
  const { path } = useRouter();
  const [registryState, setRegistryState] = useState<{ scopeKey: string; entries: SchemaRegistryEntry[] | null }>({
    scopeKey: '',
    entries: null,
  });
  const [searchQuery, setSearchQuery] = useState('');
  const [openGroups, setOpenGroups] = useState<Record<string, boolean>>({});
  const [isMobileViewport, setIsMobileViewport] = useState(() =>
    typeof window !== 'undefined' ? window.innerWidth <= 768 : false,
  );
  const asideRef = useRef<HTMLElement>(null);
  const closeBtnRef = useRef<HTMLButtonElement>(null);
  const prevMobileOpenRef = useRef(false);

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

  // VQA-016 + P777-F02: primitive scope key, honor 60s TTL cache, and prevent stale cross-scope entries
  const scopeKey = useMemo(() => buildSchemaScopeKey(authScope), [authScope]);
  const registryEntries =
    externalRegistry !== undefined
      ? externalRegistry
      : registryState.scopeKey === scopeKey
        ? registryState.entries
        : null;

  useEffect(() => {
    if (externalRegistry !== undefined) return;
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
  }, [scopeKey, externalRegistry]);

  useEffect(() => {
    if (typeof window === 'undefined') return;
    const onResize = () => setIsMobileViewport(window.innerWidth <= 768);
    onResize();
    window.addEventListener('resize', onResize);
    return () => window.removeEventListener('resize', onResize);
  }, []);

  // Mobile drawer focus entry & restoration
  useEffect(() => {
    if (isMobileViewport && isOpen && !prevMobileOpenRef.current) {
      requestAnimationFrame(() => closeBtnRef.current?.focus());
    } else if (!isOpen && prevMobileOpenRef.current) {
      requestAnimationFrame(() => {
        const trigger = document.querySelector<HTMLElement>('[data-testid="mobile-nav-toggle"]');
        trigger?.focus();
      });
    }
    prevMobileOpenRef.current = isOpen;
  }, [isOpen, isMobileViewport]);

  // Clear user-scoped search when account changes
  useEffect(() => {
    setSearchQuery('');
  }, [user?.userId]);

  // Escape dismissal + Tab / Shift+Tab focus containment inside open mobile drawer
  useEffect(() => {
    if (!isOpen) return;
    const handleKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && onClose) {
        onClose();
        return;
      }
      if (e.key === 'Tab' && isMobileViewport && asideRef.current) {
        const sel =
          'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';
        const focusables = Array.from(asideRef.current.querySelectorAll<HTMLElement>(sel)).filter((el) => {
          const r = el.getBoundingClientRect();
          return r.width > 0 && r.height > 0 && getComputedStyle(el).visibility !== 'hidden';
        });
        if (focusables.length === 0) return;
        const first = focusables[0];
        const last = focusables[focusables.length - 1];
        const active = document.activeElement as HTMLElement | null;
        if (e.shiftKey) {
          if (!active || active === first || !asideRef.current.contains(active)) {
            e.preventDefault();
            last.focus();
          }
        } else if (!active || active === last || !asideRef.current.contains(active)) {
          e.preventDefault();
          first.focus();
        }
      }
    };
    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [isOpen, onClose, isMobileViewport]);

  const sections: NavSection[] = useMemo(
    () => buildNavigationSections(registryEntries),
    [registryEntries],
  );

  const authChecker = useMemo(
    () => ({ user, isSuperAdmin, hasPermission, hasAnyPermission }),
    [user, isSuperAdmin, hasPermission, hasAnyPermission],
  );

  const query = searchQuery.trim().toLowerCase();

  const visibleSections = useMemo(() => {
    return sections
      .map((section) => {
        const items = section.items.filter((item) => {
          if (!isNavItemVisible(item, authChecker)) return false;
          if (!query) return true;
          return (
            item.label.toLowerCase().includes(query) ||
            section.title.toLowerCase().includes(query) ||
            item.path.toLowerCase().includes(query)
          );
        });
        return { ...section, items };
      })
      .filter((s) => s.items.length > 0);
  }, [sections, authChecker, query]);

  const activeNavPath = useMemo(
    () => findActiveNavPath(path, sections.flatMap((s) => s.items)),
    [path, sections],
  );

  // Auto-expand groups containing the single active route
  useEffect(() => {
    if (!activeNavPath) return;
    for (const section of sections) {
      if (section.items.some((item) => item.path === activeNavPath)) {
        setOpenGroups((prev) => (prev[section.id] ? prev : { ...prev, [section.id]: true }));
      }
    }
  }, [activeNavPath, sections]);

  const totalVisibleItems = useMemo(
    () => visibleSections.reduce((sum, s) => sum + s.items.length, 0),
    [visibleSections],
  );

  const isGroupExpanded = (section: NavSection): boolean => {
    if (collapsed && !isOpen) return true;
    if (query) return true;
    if (section.id in openGroups) return openGroups[section.id];
    // For focused/restricted roles with few authorized pages, keep groups open so no extra click is needed.
    if (totalVisibleItems <= 16) return true;
    return Boolean(section.defaultOpen);
  };

  const toggleGroup = (id: string, currentlyOpen: boolean) => {
    setOpenGroups((prev) => ({ ...prev, [id]: !currentlyOpen }));
  };

  return (
    <>
      {isOpen && (
        <div
          className="n3-sidebar-backdrop"
          onClick={onClose}
          role="presentation"
          aria-hidden="true"
        />
      )}

      <aside
        ref={asideRef}
        className={`n3-sidebar ${collapsed ? 'is-collapsed' : ''} ${isOpen ? 'is-mobile-open' : ''}`}
        aria-label="Enterprise Navigation"
        aria-hidden={isMobileViewport && !isOpen ? true : undefined}
        data-collapsed={collapsed ? 'true' : 'false'}
        style={isMobileViewport && !isOpen ? { visibility: 'hidden' } : undefined}
      >
        <div className="n3-brand-row">
          <Link to="/app/dashboard" className="n3-brand-link" onClick={onClose} title="Nexus3PL Control Tower">
            <img src={logoMark} alt="Nexus3PL" className="n3-brand-mark" />
            {(!collapsed || isOpen) && (
              <div className="n3-brand-text">
                <span className="n3-brand-name">
                  Nexus<span className="n3-brand-accent">3PL</span>
                </span>
                <span className="n3-brand-sub">Enterprise WMS</span>
              </div>
            )}
          </Link>
          {onClose && (
            <button
              ref={closeBtnRef}
              type="button"
              className="n3-sidebar-close"
              onClick={onClose}
              aria-label="Close navigation menu"
            >
              <X size={16} />
            </button>
          )}
        </div>

        {(!collapsed || isOpen) && (
          <div className="n3-nav-search-wrap">
            <div className="n3-nav-search">
              <span className="n3-nav-search-ico" aria-hidden="true">
                <Search size={13} />
              </span>
              <input
                type="text"
                className="n3-nav-search-input"
                placeholder="Filter menu…"
                aria-label="Filter navigation menu"
                value={searchQuery}
                onChange={(e) => setSearchQuery(e.target.value)}
                data-testid="sidebar-nav-search"
              />
              {searchQuery && (
                <button
                  type="button"
                  className="n3-nav-search-clear"
                  aria-label="Clear menu filter"
                  onClick={() => setSearchQuery('')}
                >
                  <X size={13} />
                </button>
              )}
            </div>
          </div>
        )}

        <nav className="n3-nav-scroll" aria-label="Primary navigation">
          {visibleSections.length === 0 ? (
            <div className="n3-nav-empty">No matching menu items</div>
          ) : (
            visibleSections.map((section) => {
              const expanded = isGroupExpanded(section);
              return (
                <div key={section.id} className="n3-nav-group">
                  {(!collapsed || isOpen) && (
                    <button
                      type="button"
                      className="n3-nav-group-btn"
                      aria-expanded={expanded}
                      onClick={() => toggleGroup(section.id, expanded)}
                    >
                      <span>{section.title}</span>
                      {expanded ? <ChevronDown size={13} aria-hidden="true" /> : <ChevronRight size={13} aria-hidden="true" />}
                    </button>
                  )}
                  {expanded && (
                    <ul className="n3-nav-list">
                      {section.items.map((item) => {
                        const active = isRouteActive(path, item, activeNavPath);
                        return (
                          <li key={item.path}>
                            <Link
                              to={item.path}
                              className={`n3-nav-link ${active ? 'is-active' : ''}`}
                              aria-current={active ? 'page' : undefined}
                              aria-label={collapsed && !isOpen ? item.label : undefined}
                              title={collapsed && !isOpen ? item.label : item.label}
                              onClick={onClose}
                            >
                              <AppIcon name={item.icon} size="sm" className="n3-nav-ico" />
                              {(!collapsed || isOpen) && (
                                <span className="n3-nav-label">{item.label}</span>
                              )}
                            </Link>
                          </li>
                        );
                      })}
                    </ul>
                  )}
                </div>
              );
            })
          )}
        </nav>

        <div className="n3-sidebar-foot">
          {(!collapsed || isOpen) && <span>Nexus3PL Operations</span>}
          {onToggleCollapse && (
            <button
              type="button"
              className="n3-collapse-btn"
              onClick={onToggleCollapse}
              aria-label={collapsed ? 'Expand sidebar navigation' : 'Collapse sidebar navigation'}
              title={collapsed ? 'Expand sidebar' : 'Collapse sidebar'}
              data-testid="sidebar-collapse-toggle"
            >
              {collapsed ? <PanelLeftOpen size={14} /> : <PanelLeftClose size={14} />}
            </button>
          )}
        </div>
      </aside>
    </>
  );
};
