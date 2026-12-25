import React from 'react';
import { AppIcon } from '../common/AppIcon';
import { Button } from '../ui';
import type { AnalyticsClientOption, ObservationWindowValue } from '../../services/inventoryIntelligenceApi';

export interface AnalyticsFilterBarProps {
  facilityCode: string;
  facilityName: string;
  facilityTimezone?: string | null;
  facilityLocalDate?: string | null;
  countryCode?: string | null;
  isClientUser: boolean;
  clientLabel?: string | null;
  clients: AnalyticsClientOption[];
  selectedClientId: string;
  onClientChange: (clientId: string) => void;
  asOfDate: string;
  onAsOfDateChange?: (date: string) => void;
  showDateFilter?: boolean;
  observationWindow?: ObservationWindowValue;
  onObservationWindowChange?: (window: ObservationWindowValue) => void;
  showWindowFilter?: boolean;
  onRefresh: () => void;
  isRefreshing?: boolean;
  refreshButtonTestId?: string;
  extraActions?: React.ReactNode;
}

export const AnalyticsFilterBar: React.FC<AnalyticsFilterBarProps> = ({
  facilityCode,
  facilityName,
  facilityTimezone,
  facilityLocalDate,
  countryCode,
  isClientUser,
  clientLabel,
  clients,
  selectedClientId,
  onClientChange,
  asOfDate,
  onAsOfDateChange,
  showDateFilter = false,
  observationWindow,
  onObservationWindowChange,
  showWindowFilter = false,
  onRefresh,
  isRefreshing = false,
  refreshButtonTestId = 'analytics-refresh-btn',
  extraActions,
}) => (
  <div className="analytics-filter-bar" data-testid="analytics-filter-bar">
    <div className="analytics-filter-controls">
      <div className="analytics-scope-caption" data-testid="analytics-active-facility" title={`${facilityCode} — ${facilityName}${countryCode ? ` (${countryCode})` : ''}`}>
        <AppIcon name="Warehouse" size={13} />
        <span>
          {facilityCode}
          {facilityTimezone ? ` · ${facilityTimezone}` : ''}
          {facilityLocalDate ? ` · Local: ${facilityLocalDate}` : ''}
        </span>
      </div>

      {isClientUser ? (
        <div className="analytics-context-pill" data-testid="analytics-client-scope-badge">
          <AppIcon name="Building2" size={14} />
          <span>Tenant: {clientLabel || 'Assigned Client'}</span>
        </div>
      ) : (
        <div className="analytics-filter-field">
          <label htmlFor="analytics-client-filter">Client Scope</label>
          <select
            id="analytics-client-filter"
            data-testid="analytics-client-filter"
            className="ui-select"
            value={selectedClientId}
            onChange={(e) => onClientChange(e.target.value)}
          >
            <option value="">All Facility Clients</option>
            {clients.map((c) => (
              <option key={c.id} value={c.id}>
                {c.accountCode} — {c.companyName}
                {c.currency ? ` (${c.currency})` : ''}
              </option>
            ))}
          </select>
        </div>
      )}

      {showDateFilter && onAsOfDateChange && (
        <div className="analytics-filter-field">
          <label htmlFor="analytics-asof-date">Snapshot Date (UTC)</label>
          <input
            id="analytics-asof-date"
            data-testid="analytics-asof-date"
            className="ui-input"
            type="date"
            value={asOfDate}
            onChange={(e) => onAsOfDateChange(e.target.value)}
          />
        </div>
      )}

      {showWindowFilter && observationWindow && onObservationWindowChange && (
        <div className="analytics-filter-field">
          <label htmlFor="analytics-window-filter">Observation Window</label>
          <select
            id="analytics-window-filter"
            data-testid="analytics-window-filter"
            className="ui-select"
            value={observationWindow}
            onChange={(e) => onObservationWindowChange(e.target.value as ObservationWindowValue)}
          >
            <option value="Days30">30 Days</option>
            <option value="Days90">90 Days</option>
            <option value="Days180">180 Days</option>
            <option value="Days365">365 Days</option>
          </select>
        </div>
      )}
    </div>

    <div className="analytics-filter-actions">
      <Button
        type="button"
        variant="secondary"
        size="sm"
        onClick={onRefresh}
        disabled={isRefreshing}
        data-testid={refreshButtonTestId}
        leftIcon={<AppIcon name="RefreshCw" size={14} />}
      >
        {isRefreshing ? 'Refreshing…' : 'Refresh View'}
      </Button>
      {extraActions}
    </div>
  </div>
);
