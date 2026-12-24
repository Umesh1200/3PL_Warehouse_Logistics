import React, { useMemo } from 'react';
import { Building2, LogOut, Menu, RefreshCw, Search } from 'lucide-react';
import { useAuth } from '../../context/AuthContext';
import { useFacility } from '../../context/FacilityContext';
import { useRouter } from '../../context/RouterContext';
import { DropdownMenu, FacilitySelector, type SelectOption } from '../ui';

export interface HeaderProps {
  onToggleNav?: () => void;
  onOpenCommandPalette?: () => void;
}

export const Header: React.FC<HeaderProps> = ({ onToggleNav, onOpenCommandPalette }) => {
  const { user, logout } = useAuth();
  const { facilities, activeFacility, setActiveFacility, isLoadingFacilities, refreshFacilities } = useFacility();
  const { navigate } = useRouter();

  const facilityOptions: SelectOption[] = useMemo(
    () =>
      facilities.map((fac) => ({
        value: fac.id,
        label: `${fac.facilityCode} — ${fac.name}`,
        sublabel: [fac.countryCode, fac.timezone].filter(Boolean).join(' · ') || undefined,
      })),
    [facilities],
  );

  const handleFacilityChange = (id: string) => {
    const selected = facilities.find((f) => f.id === id);
    if (selected) setActiveFacility(selected);
  };

  const handleSignOut = () => {
    logout();
    navigate('/login', { replace: true });
  };

  const primaryRole = user?.roles && user.roles.length > 0 ? user.roles[0] : 'User';
  const fullName = user ? `${user.firstName || ''} ${user.lastName || ''}`.trim() || user.email || 'User' : 'User';
  const initials = user
    ? `${user.firstName?.[0] || user.email?.[0] || 'U'}${user.lastName?.[0] || ''}`.toUpperCase()
    : 'U';

  return (
    <header className="n3-header" aria-label="Application toolbar">
      <div className="n3-header-left">
        {onToggleNav && (
          <button
            type="button"
            className="n3-icon-btn n3-mobile-toggle"
            onClick={onToggleNav}
            aria-label="Toggle navigation drawer"
            data-testid="mobile-nav-toggle"
          >
            <Menu size={18} />
          </button>
        )}

        <div className="n3-fac-slot" role="group" aria-label="Active Warehouse Facility">
          {isLoadingFacilities ? (
            <span className="n3-fac-empty">Loading facilities…</span>
          ) : facilityOptions.length > 0 ? (
            <FacilitySelector
              id="header-facility-selector"
              label="Active Warehouse Facility"
              value={activeFacility?.id || ''}
              onChange={handleFacilityChange}
              options={facilityOptions}
              placeholder="Select facility…"
            />
          ) : (
            <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
              <span className="n3-fac-empty">No authorized facilities</span>
              <button
                type="button"
                className="n3-icon-btn"
                aria-label="Retry loading facilities"
                title="Retry loading facilities"
                onClick={() => void refreshFacilities()}
              >
                <RefreshCw size={14} />
              </button>
            </div>
          )}
        </div>

        {activeFacility?.timezone && (
          <span className="n3-fac-meta" title={`Timezone: ${activeFacility.timezone}`}>
            {activeFacility.countryCode ? `${activeFacility.countryCode} · ` : ''}
            {activeFacility.timezone}
          </span>
        )}
      </div>

      <div className="n3-header-right">
        {onOpenCommandPalette && (
          <button
            type="button"
            className="n3-cmd-trigger"
            onClick={onOpenCommandPalette}
            aria-label="Open command palette (Ctrl+K)"
            data-testid="command-palette-trigger"
          >
            <Search size={14} aria-hidden="true" />
            <span className="n3-cmd-label">Search routes…</span>
            <span className="n3-kbd" aria-hidden="true">Ctrl K</span>
          </button>
        )}

        {user?.companyName && (
          <span className="n3-tenant-chip" title={`Tenant: ${user.companyName}`}>
            <Building2 size={12} aria-hidden="true" />
            <span>{user.companyName}</span>
          </span>
        )}

        <div className="n3-profile-menu-desktop">
          <DropdownMenu
            triggerLabel={`${fullName} (${primaryRole})`}
            items={[
              {
                id: 'identity',
                label: `${fullName}${user?.email ? ` · ${user.email}` : ''}`,
                disabled: true,
                onSelect: () => {},
              },
              {
                id: 'role',
                label: `Role: ${primaryRole}`,
                disabled: true,
                onSelect: () => {},
              },
              {
                id: 'signout',
                label: 'Sign out',
                onSelect: handleSignOut,
              },
            ]}
          />
        </div>

        <button
          type="button"
          className="n3-icon-btn"
          onClick={handleSignOut}
          aria-label="Sign out of operations portal"
          title="Sign out"
        >
          <LogOut size={16} />
        </button>

        <span className="n3-avatar n3-avatar-mobile-only" aria-hidden="true" title={fullName}>
          {initials}
        </span>
      </div>
    </header>
  );
};
