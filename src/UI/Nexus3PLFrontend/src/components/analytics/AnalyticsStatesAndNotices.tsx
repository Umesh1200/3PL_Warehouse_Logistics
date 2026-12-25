import React from 'react';
import { Alert, EmptyState, ErrorState, LoadingState } from '../ui';

export const AnalyticsMethodologyNotice: React.FC<{
  title?: string;
  methodology: string;
  provenance?: string;
}> = ({ title = 'Methodology', methodology, provenance }) => (
  <Alert tone="info" role="note" data-testid="analytics-methodology-notice" className="analytics-footnote">
    <strong>{title}:</strong> {methodology}
    {provenance && <div style={{ marginTop: '0.15rem', opacity: 0.9 }}>{provenance}</div>}
  </Alert>
);

export const AdvisoryNoticeBanner: React.FC<{
  message?: string;
}> = ({
  message = 'Read-only advisory view — does not modify stock, allocations, or billing.',
}) => (
  <Alert tone="info" role="status" data-testid="advisory-notice-banner" className="analytics-footnote">
    {message}
  </Alert>
);

export const AnalyticsLoadingState: React.FC<{ label?: string }> = ({
  label = 'Loading authoritative analytics projections…',
}) => (
  <LoadingState
    label={label}
    description="Fetching live facility-scoped data from the Nexus 3PL analytics engine."
    className="analytics-state-box"
    data-testid="analytics-loading-state"
  />
);

export const AnalyticsEmptyState: React.FC<{
  title: string;
  description: string;
  action?: React.ReactNode;
  testId?: string;
}> = ({ title, description, action, testId = 'analytics-empty-state' }) => (
  <EmptyState
    title={title}
    description={description}
    action={action}
    className="analytics-state-box"
    data-testid={testId}
  />
);

export const AnalyticsErrorState: React.FC<{
  title?: string;
  message: string;
  onRetry?: () => void;
  testId?: string;
}> = ({ title = 'Unable to load analytics data', message, onRetry, testId = 'analytics-error-state' }) => (
  <ErrorState
    title={title}
    message={message}
    onRetry={onRetry}
    className="analytics-state-box"
    data-testid={testId}
  />
);
