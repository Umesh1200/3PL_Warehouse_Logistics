import React from 'react';
import { PutawayTaskDto, ReceivingSessionDto } from '../../types/inbound';
import { AppIcon } from '../common/AppIcon';
import { Badge } from '../ui';
import { Link } from '../../context/RouterContext';

export interface WorkQueuesSectionProps {
  putawayTasks: PutawayTaskDto[];
  putawayTotalCount: number;
  loadingPutaway: boolean;
  putawayRestricted: boolean;
  putawayError: string | null;
  canExecutePutaway?: boolean;
  receivingSessions: ReceivingSessionDto[];
  receivingTotalCount: number;
  loadingReceiving: boolean;
  receivingRestricted: boolean;
  receivingError: string | null;
  canExecuteReceiving?: boolean;
}

export const WorkQueuesSection: React.FC<WorkQueuesSectionProps> = ({
  putawayTasks,
  putawayTotalCount,
  loadingPutaway,
  putawayRestricted,
  putawayError,
  canExecutePutaway = false,
  receivingSessions,
  receivingTotalCount,
  loadingReceiving,
  receivingRestricted,
  receivingError,
  canExecuteReceiving = false,
}) => {
  const getPutawayStatusBadge = (status: string) => {
    switch (status) {
      case 'Pending':
        return <Badge tone="warning" dot>Pending (Unassigned)</Badge>;
      case 'Assigned':
        return <Badge tone="info" dot>Assigned</Badge>;
      case 'InTransit':
        return <Badge tone="info" dot>In Transit</Badge>;
      case 'Completed':
        return <Badge tone="success" dot>Completed</Badge>;
      case 'ExceptionHold':
      case 'Cancelled':
        return <Badge tone="danger" dot>{status}</Badge>;
      default:
        return <Badge tone="neutral">{status}</Badge>;
    }
  };

  const getReceivingStatusBadge = (status: string) => {
    switch (status) {
      case 'Started':
        return <Badge tone="info" dot>Started</Badge>;
      case 'InProgress':
        return <Badge tone="info" dot>In Progress</Badge>;
      case 'Completed':
        return <Badge tone="success" dot>Completed</Badge>;
      case 'Flagged':
        return <Badge tone="warning" dot>Flagged</Badge>;
      case 'Cancelled':
        return <Badge tone="danger" dot>Cancelled</Badge>;
      default:
        return <Badge tone="neutral">{status}</Badge>;
    }
  };

  return (
    <div className="work-queues-grid" role="region" aria-label="Warehouse Execution Queues">
      {/* 1. Directed Putaway Staging Queue */}
      <div className="queue-card" data-testid="queue-putaway">
        <div className="queue-header">
          <div className="queue-title-group">
            <AppIcon name="PackageCheck" size="sm" color="primary" />
            <h3 className="queue-title">Directed Putaway Queue</h3>
            {!loadingPutaway && !putawayRestricted && (
              <Badge tone="neutral">{putawayTotalCount} active</Badge>
            )}
          </div>
          {canExecutePutaway && (
            <Link to="/app/inbound/putaway" className="queue-action-link" aria-label="Launch RF Scanner">
              <span>Launch RF Scanner</span>
              <AppIcon name="ChevronRight" size="xs" color="primary" />
            </Link>
          )}
        </div>

        {putawayRestricted ? (
          <div className="queue-empty">
            <AppIcon name="Lock" size="md" color="muted" />
            <p><strong>Queue listing requires inbound:view authorization.</strong></p>
            {canExecutePutaway && (
              <Link
                to="/app/inbound/putaway"
                className="ui-btn ui-btn-primary"
                role="button"
                aria-label="Launch RF Putaway Scanner"
                style={{ display: 'inline-flex', alignItems: 'center', gap: '6px', marginTop: '6px' }}
              >
                <AppIcon name="PackageCheck" size="xs" color="inverse" />
                <span>Launch RF Putaway Scanner</span>
              </Link>
            )}
          </div>
        ) : putawayError ? (
          <div className="queue-empty is-error">
            <AppIcon name="AlertTriangle" size="md" color="danger" />
            <p>{putawayError}</p>
          </div>
        ) : loadingPutaway ? (
          <div className="queue-skeleton-pad">
            <div className="skeleton-line" />
            <div className="skeleton-line" />
            <div className="skeleton-line" />
          </div>
        ) : putawayTasks.length === 0 ? (
          <div className="queue-empty">
            <AppIcon name="CheckCircle2" size="lg" color="success" />
            <p><strong>Staging buffer is clear</strong></p>
            <p className="queue-empty-sub">All received pallets have been directed or assigned to racks.</p>
          </div>
        ) : (
          <div
            className="queue-table-wrap"
            tabIndex={0}
            role="region"
            aria-label="Pending directed putaway tasks table"
          >
            <div className="queue-subhead">
              Showing top {putawayTasks.length} of {putawayTotalCount} active staging tasks
            </div>
            <table className="queue-table" aria-label="Pending Directed Putaway Tasks">
              <thead>
                <tr>
                  <th scope="col">LPN</th>
                  <th scope="col">SKU / Item</th>
                  <th scope="col">Staging &rarr; Rack</th>
                  <th scope="col" className="is-num">Qty</th>
                  <th scope="col" className="is-end">Status</th>
                </tr>
              </thead>
              <tbody>
                {putawayTasks.slice(0, 5).map((t) => (
                  <tr key={t.id}>
                    <td>
                      <code className="ct-lpn-code">
                        {t.lpnCode || t.id.substring(0, 8)}
                      </code>
                    </td>
                    <td>
                      <div className="ct-cell-strong">{t.sku}</div>
                      <div className="ct-cell-sub">{t.itemDescription}</div>
                    </td>
                    <td className="ct-cell-route">
                      {t.sourceLocationCode} &rarr; <strong>{t.suggestedLocationCode}</strong>
                    </td>
                    <td className="is-num ct-tabular">{t.quantity}</td>
                    <td className="is-end">{getPutawayStatusBadge(t.status)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>

      {/* 2. Inbound Goods Receiving Sessions */}
      <div className="queue-card" data-testid="queue-receiving">
        <div className="queue-header">
          <div className="queue-title-group">
            <AppIcon name="ArrowDownToLine" size="sm" color="primary" />
            <h3 className="queue-title">Active Receiving Sessions</h3>
            {!loadingReceiving && !receivingRestricted && (
              <Badge tone="neutral">{receivingTotalCount} active</Badge>
            )}
          </div>
          {canExecuteReceiving && (
            <Link to="/app/inbound" className="queue-action-link" aria-label="Receiving Hub — go to Inbound Receiving">
              <span>Receiving Hub</span>
              <AppIcon name="ChevronRight" size="xs" color="primary" />
            </Link>
          )}
        </div>

        {receivingRestricted ? (
          <div className="queue-empty">
            <AppIcon name="Lock" size="md" color="muted" />
            <p><strong>Queue listing requires inbound:view authorization.</strong></p>
            {canExecuteReceiving && (
              <Link
                to="/app/inbound"
                className="ui-btn ui-btn-primary"
                role="button"
                aria-label="Open Inbound Receiving"
                style={{ display: 'inline-flex', alignItems: 'center', gap: '6px', marginTop: '6px' }}
              >
                <AppIcon name="ArrowDownToLine" size="xs" color="inverse" />
                <span>Open Inbound Receiving</span>
              </Link>
            )}
          </div>
        ) : receivingError ? (
          <div className="queue-empty is-error">
            <AppIcon name="AlertTriangle" size="md" color="danger" />
            <p>{receivingError}</p>
          </div>
        ) : loadingReceiving ? (
          <div className="queue-skeleton-pad">
            <div className="skeleton-line" />
            <div className="skeleton-line" />
            <div className="skeleton-line" />
          </div>
        ) : receivingSessions.length === 0 ? (
          <div className="queue-empty">
            <AppIcon name="CheckCircle2" size="lg" color="success" />
            <p><strong>No active sessions at dock doors</strong></p>
            <p className="queue-empty-sub">Create a new receiving check-in when an inbound trailer arrives.</p>
          </div>
        ) : (
          <div
            className="queue-table-wrap"
            tabIndex={0}
            role="region"
            aria-label="Active inbound receiving sessions table"
          >
            <div className="queue-subhead">
              Showing top {receivingSessions.length} of {receivingTotalCount} active sessions
            </div>
            <table className="queue-table" aria-label="Active Inbound Receiving Sessions">
              <thead>
                <tr>
                  <th scope="col">Session #</th>
                  <th scope="col">Dock / Trailer</th>
                  <th scope="col" className="is-num">Lines</th>
                  <th scope="col" className="is-end">Status</th>
                </tr>
              </thead>
              <tbody>
                {receivingSessions.slice(0, 5).map((s) => (
                  <tr key={s.id}>
                    <td>
                      <code className="ct-lpn-code">
                        {s.sessionNumber}
                      </code>
                    </td>
                    <td>
                      <div className="ct-cell-strong">{s.doorNumber || 'Unassigned Door'}</div>
                      <div className="ct-cell-sub">{s.trailerNumber || 'No trailer ref'}</div>
                    </td>
                    <td className="is-num ct-tabular">{s.lines?.length ?? 0}</td>
                    <td className="is-end">{getReceivingStatusBadge(s.status)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </div>
  );
};
