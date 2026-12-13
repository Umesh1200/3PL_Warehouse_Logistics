import React, { useEffect, useMemo, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { useFacility } from '../../context/FacilityContext';
import { PermissionGuard } from '../../components/auth/PermissionGuard';
import { WorkforceOverviewTab } from './Workforce/WorkforceOverviewTab';
import { WorkerProductivityTasksTab } from './Workforce/WorkerProductivityTasksTab';
import { UtilizationIdleAnalysisTab } from './Workforce/UtilizationIdleAnalysisTab';
import { LaborCostsStandardsTab } from './Workforce/LaborCostsStandardsTab';
import '../../styles/analytics.css';

type WorkforceTabKey = 'overview' | 'productivity' | 'utilization' | 'costs-standards';

function getCanonicalUtcDateIso(): string {
  return new Date().toISOString().slice(0, 10);
}

function addDaysIso(dateIso: string, deltaDays: number): string {
  const dt = new Date(`${dateIso}T00:00:00Z`);
  dt.setUTCDate(dt.getUTCDate() + deltaDays);
  return dt.toISOString().slice(0, 10);
}

export const WorkforceIntelligencePage: React.FC = () => {
  const { user, isDriver, isClient, isSuperAdmin, hasPermission } = useAuth();
  const { activeFacility } = useFacility();

  const canWorkforceView = isSuperAdmin || hasPermission('analytics:workforce:view');
  const canSelfView = hasPermission('analytics:workforce:self-view');
  const canCostView = isSuperAdmin || hasPermission('analytics:workforce:cost-view');
  const canManageStandards = isSuperAdmin || hasPermission('analytics:workforce:manage-standards');

  const isSelfViewOnly = !canWorkforceView && !canCostView && !canManageStandards && canSelfView;

  const availableTabs = useMemo(() => {
    const list: Array<{ key: WorkforceTabKey; label: string }> = [];
    if (canWorkforceView) {
      list.push({ key: 'overview', label: 'Workforce Overview & Departments' });
    }
    if (canWorkforceView || canSelfView) {
      list.push({ key: 'productivity', label: 'Worker Productivity & Tasks' });
      list.push({ key: 'utilization', label: 'Utilization, Time & Idle' });
    }
    if (canWorkforceView || canCostView || canManageStandards) {
      list.push({ key: 'costs-standards', label: 'Labor Costs & Standards' });
    }
    return list;
  }, [canWorkforceView, canSelfView, canCostView, canManageStandards]);

  const [activeTab, setActiveTab] = useState<WorkforceTabKey>(
    canWorkforceView ? 'overview' : canSelfView ? 'productivity' : 'costs-standards'
  );
  const [asOfDate, setAsOfDate] = useState<string>(getCanonicalUtcDateIso);
  const [rangeDays, setRangeDays] = useState<number>(7);
  const [drilldownDepartment, setDrilldownDepartment] = useState<string>('');
  const [refreshTick, setRefreshTick] = useState<number>(0);

  // Ensure activeTab is always one of the caller's authorized tabs
  useEffect(() => {
    if (availableTabs.length > 0 && !availableTabs.some((t) => t.key === activeTab)) {
      setActiveTab(availableTabs[0].key);
    }
  }, [availableTabs, activeTab]);

  // Reset scope-specific filters on facility switch
  useEffect(() => {
    setDrilldownDepartment('');
    setAsOfDate(getCanonicalUtcDateIso());
  }, [activeFacility?.id]);

  // Explicit principal denials (zero API calls)
  if (isDriver) {
    return (
      <div className="analytics-page" data-testid="workforce-driver-denied">
        <div className="analytics-state-box" role="alert">
          <h2>Access Denied (HTTP 403)</h2>
          <p>Drivers are not authorized to access Workforce Analytics or employee labor records.</p>
        </div>
      </div>
    );
  }

  if (isClient) {
    return (
      <div className="analytics-page" data-testid="workforce-client-denied">
        <div className="analytics-state-box" role="alert">
          <h2>Access Denied (HTTP 403)</h2>
          <p>Client accounts are not authorized to access internal warehouse workforce or employee labor records.</p>
        </div>
      </div>
    );
  }

  const startDate = addDaysIso(asOfDate, -rangeDays);
  const endDate = asOfDate;
  const scopeKey = `${activeFacility?.id ?? 'NONE'}::${asOfDate}::${rangeDays}`;

  return (
    <PermissionGuard
      requiredPermissions={[
        'analytics:workforce:view',
        'analytics:workforce:self-view',
        'analytics:workforce:cost-view',
        'analytics:workforce:manage-standards',
      ]}
    >
      <div className="analytics-page" data-testid="workforce-intelligence-page">
        <div className="analytics-header-row">
          <div className="analytics-title-group">
            <h1>Workforce Intelligence</h1>
            <p className="analytics-panel-subtitle">
              {isSelfViewOnly
                ? 'Personal productivity, task execution variance, and time utilization (self-scoped).'
                : 'Enterprise labor productivity, engineered standards, dynamic shift utilization, and authoritative labor cost intelligence.'}
            </p>
          </div>
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: '8px', alignItems: 'center' }}>
            {activeFacility && (
              <span className="analytics-context-pill" data-testid="workforce-active-facility-pill">
                Facility: <strong>{activeFacility.facilityCode}</strong> — {activeFacility.name}
                {activeFacility.countryCode ? ` (${activeFacility.countryCode})` : ''}
              </span>
            )}
            <span className="analytics-context-pill" data-testid="workforce-access-mode-pill">
              Mode:{' '}
              <strong>
                {isSelfViewOnly
                  ? 'Self-View Only'
                  : canCostView
                    ? 'Workforce + Cost Analyst'
                    : 'Workforce Manager (Costs Restricted)'}
              </strong>
            </span>
          </div>
        </div>

        {/* Filter Bar */}
        <div className="analytics-filter-bar" data-testid="workforce-filter-bar">
          <div className="analytics-filter-controls">
            <label className="analytics-filter-field">
              <span>As-Of UTC Date</span>
              <input
                type="date"
                value={asOfDate}
                onChange={(e) => setAsOfDate(e.target.value || getCanonicalUtcDateIso())}
                data-testid="workforce-asof-date"
              />
            </label>
            <label className="analytics-filter-field">
              <span>Reporting Window</span>
              <select
                value={rangeDays}
                onChange={(e) => setRangeDays(Number(e.target.value))}
                data-testid="workforce-range-select"
              >
                <option value={7}>Last 7 Days</option>
                <option value={14}>Last 14 Days</option>
                <option value={30}>Last 30 Days</option>
              </select>
            </label>
          </div>
          <div className="analytics-filter-actions">
            <button
              type="button"
              className="btn btn-secondary"
              onClick={() => setRefreshTick((n) => n + 1)}
              data-testid="workforce-refresh-btn"
            >
              Refresh Data
            </button>
          </div>
        </div>

        {/* Tabs */}
        <div className="analytics-tabs" role="tablist" aria-label="Workforce Intelligence sections" data-testid="workforce-tabs">
          {availableTabs.map((tab) => (
            <button
              key={tab.key}
              type="button"
              role="tab"
              aria-selected={activeTab === tab.key}
              className={`analytics-tab-btn ${activeTab === tab.key ? 'active' : ''}`}
              onClick={() => setActiveTab(tab.key)}
              data-testid={`workforce-tab-${tab.key}`}
            >
              {tab.label}
            </button>
          ))}
        </div>

        {!activeFacility && !isSelfViewOnly ? (
          <div className="analytics-state-box" data-testid="workforce-no-facility">
            <h2>Select a Facility</h2>
            <p>Choose an authorized warehouse facility from the top bar to load Workforce Intelligence.</p>
          </div>
        ) : (
          <>
            {activeTab === 'overview' && canWorkforceView && activeFacility && (
              <WorkforceOverviewTab
                key={`overview::${scopeKey}`}
                facilityId={activeFacility.id}
                asOfDate={asOfDate}
                startDate={startDate}
                endDate={endDate}
                canViewCosts={canCostView}
                canManageStandards={canManageStandards}
                refreshTick={refreshTick}
                onSelectDepartment={(dept) => {
                  setDrilldownDepartment(dept);
                  setActiveTab('productivity');
                }}
              />
            )}

            {activeTab === 'productivity' && (canWorkforceView || canSelfView) && (
              <WorkerProductivityTasksTab
                key={`productivity::${scopeKey}`}
                facilityId={activeFacility?.id ?? ''}
                startDate={startDate}
                endDate={endDate}
                currentUserId={user?.userId ?? ''}
                isSelfViewOnly={isSelfViewOnly}
                canViewCosts={canCostView}
                initialDepartment={drilldownDepartment}
                refreshTick={refreshTick}
              />
            )}

            {activeTab === 'utilization' && (canWorkforceView || canSelfView) && (
              <UtilizationIdleAnalysisTab
                key={`utilization::${scopeKey}`}
                facilityId={activeFacility?.id ?? ''}
                asOfDate={asOfDate}
                startDate={startDate}
                endDate={endDate}
                currentUserId={user?.userId ?? ''}
                isSelfViewOnly={isSelfViewOnly}
                refreshTick={refreshTick}
              />
            )}

            {activeTab === 'costs-standards' && (canWorkforceView || canCostView || canManageStandards) && activeFacility && (
              <LaborCostsStandardsTab
                key={`costs-standards::${scopeKey}`}
                facilityId={activeFacility.id}
                startDate={startDate}
                endDate={endDate}
                canViewCosts={canCostView}
                canViewStandards={canWorkforceView}
                canManageStandards={canManageStandards}
                refreshTick={refreshTick}
              />
            )}
          </>
        )}
      </div>
    </PermissionGuard>
  );
};
