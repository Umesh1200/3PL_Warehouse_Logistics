import React from 'react';
import { AppIcon } from '../common/AppIcon';

export const AnalyticsMethodologyNotice: React.FC<{
  title?: string;
  methodology: string;
  provenance?: string;
}> = ({ title = 'Calculation Methodology & Provenance', methodology, provenance }) => (
  <div className="analytics-notice info" role="note" data-testid="analytics-methodology-notice">
    <AppIcon name="Info" size={16} />
    <div>
      <strong>{title}:</strong> {methodology}
      {provenance && <div style={{ marginTop: '0.2rem', opacity: 0.9 }}>{provenance}</div>}
    </div>
  </div>
);

export const AdvisoryNoticeBanner: React.FC<{
  message?: string;
}> = ({
  message = 'Advisory Read-Only Analytics: These visualizations reflect authoritative warehouse projections and never mutate stock ledgers, allocations, or billing balances.',
}) => (
  <div className="analytics-notice info" role="status" data-testid="advisory-notice-banner">
    <AppIcon name="ShieldCheck" size={16} />
    <span>{message}</span>
  </div>
);

export const AnalyticsLoadingState: React.FC<{ label?: string }> = ({
  label = 'Loading authoritative analytics projections…',
}) => (
  <div className="analytics-state-box" role="status" aria-live="polite" data-testid="analytics-loading-state">
    <AppIcon name="RefreshCw" size={24} />
    <h4>{label}</h4>
    <p>Fetching live facility-scoped data from the Nexus 3PL analytics engine.</p>
  </div>
);

export const AnalyticsEmptyState: React.FC<{
  title: string;
  description: string;
  action?: React.ReactNode;
  testId?: string;
}> = ({ title, description, action, testId = 'analytics-empty-state' }) => (
  <div className="analytics-state-box" data-testid={testId}>
    <AppIcon name="Boxes" size={26} />
    <h4>{title}</h4>
    <p>{description}</p>
    {action}
  </div>
);

export const AnalyticsErrorState: React.FC<{
  title?: string;
  message: string;
  onRetry?: () => void;
  testId?: string;
}> = ({ title = 'Unable to load analytics data', message, onRetry, testId = 'analytics-error-state' }) => (
  <div className="analytics-state-box" role="alert" data-testid={testId}>
    <AppIcon name="AlertTriangle" size={26} />
    <h4>{title}</h4>
    <p>{message}</p>
    {onRetry && (
      <button type="button" className="btn btn-primary" onClick={onRetry}>
        <AppIcon name="RefreshCw" size={14} /> Retry
      </button>
    )}
  </div>
);
