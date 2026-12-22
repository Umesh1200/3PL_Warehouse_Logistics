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
  const [internalRegistry, setInternalRegistry] = useState<SchemaRegistryEntry[] | null>(null);
  const [searchQuery, setSearchQuery] = useState('');
  const [openGroups, setOpenGroups] = useState<Record<string, boolean>>({});
  const asideRef = useRef<HTMLElement>(null);

  const registryEntries = externalRegistry !== undefined ? externalRegistry : internalRegistry;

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

  // VQA-016 fix: primitive scope key + honor 60s TTL cache (no revalidate:true thrash on every route)
  const scopeKey = useMemo(() => buildSchemaScopeKey(authScope), [authScope]);

  useEffect(() => {
    if (externalRegistry !== undefined) return;
    if (!user?.userId || normalizeUserTypeStrict(user.userType) === UserType.Driver) {
      setInternalRegistry(null);
      return;
    }

    let active = true;
    schemaService
      .getRegistry(authScope)
      .then((entries) => {
        if (active) setInternalRegistry(entries);
      })
      .catch(() => {
        if (active) setInternalRegistry(null);
      });

    return () => {
      active = false;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [scopeKey, externalRegistry]);

  // Clear user-scoped search when account changes
  useEffect(() => {
    setSearchQuery('');
  }, [user?.userId]);

  // Escape key listener to close mobile sidebar drawer
  useEffect(() => {
    if (!isOpen || !onClose) return;
    const handleKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [isOpen, onClose]);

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

  // Auto-expand groups containing the active route
  useEffect(() => {
    for (const section of sections) {
      if (section.items.some((item) => isRouteActive(path, item))) {
        setOpenGroups((prev) => (prev[section.id] ? prev : { ...prev, [section.id]: true }));
      }
    }
  }, [path, sections]);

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
        data-collapsed={collapsed ? 'true' : 'false'}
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
                type="search"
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

        <nav className="n3-nav-scroll">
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
                        const active = isRouteActive(path, item);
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
