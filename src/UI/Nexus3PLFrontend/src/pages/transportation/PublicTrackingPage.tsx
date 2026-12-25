import React, { useEffect, useState } from 'react';
import { Link } from '../../context/RouterContext';
import { dispatchFleetOpsApi } from '../../services/fleetApi';
import { PublicTrackingViewDto } from '../../types/fleet';
import { formatUtcDateTime } from '../../utils/billingFormatters';
import { Alert } from '../../components/ui';
import '../../styles/billing.css';

export const PublicTrackingPage: React.FC<{ token: string }> = ({ token }) => {
  const [data, setData] = useState<PublicTrackingViewDto | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    let active = true;
    setLoading(true);
    setError(null);
    setData(null);
    dispatchFleetOpsApi
      .resolvePublicTracking(token)
      .then((res) => {
        if (active) setData(res);
      })
      .catch((err) => {
        if (active) {
          setData(null);
          setError(err instanceof Error ? err.message : 'Tracking link is expired, revoked, or invalid.');
        }
      })
      .finally(() => {
        if (active) setLoading(false);
      });
    return () => {
      active = false;
    };
  }, [token]);

  return (
    <main id="main-content" tabIndex={-1} style={{ maxWidth: 680, margin: '3rem auto', padding: '0 1rem' }} data-testid="public-tracking-page">
      <div className="billing-card">
        <div className="billing-card-header">
          <div>
            <h1 className="billing-card-title">Public Shipment Tracking</h1>
            <p className="billing-card-subtitle">Privacy-masked milestone tracking via tokenized share</p>
          </div>
        </div>
        {loading && <div className="billing-empty">Loading tracking milestones...</div>}
        {error && (
          <Alert tone="danger" role="alert">
            {error}
          </Alert>
        )}
        <div style={{ marginTop: '1rem' }}>
          <Link to="/" className="btn btn-secondary" style={{ display: 'inline-flex', alignItems: 'center' }}>
            Back to Nexus3PL Home
          </Link>
        </div>
        {data && (
          <div>
            <div className="billing-grid-2" style={{ marginBottom: '1rem' }}>
              <div><strong>Tracking #:</strong> <code>{data.trackingNumber}</code></div>
              <div><strong>Carrier:</strong> <code>{data.carrierCode}</code></div>
              <div><strong>Status:</strong> {data.currentStatus}</div>
              <div><strong>Recipient (Masked):</strong> {data.maskedRecipientName}</div>
              <div><strong>Destination:</strong> {data.destinationCity}, {data.destinationState} ({data.maskedPostalCode})</div>
              <div><strong>Link Expires:</strong> {formatUtcDateTime(data.expiresAtUtc)}</div>
            </div>
            <h2>Milestones</h2>
            {data.milestones.length === 0 ? (
              <div className="billing-empty">No carrier milestones recorded yet.</div>
            ) : (
              <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Shipment tracking milestones table">
                <table className="billing-table">
                  <thead>
                    <tr>
                      <th>Time (UTC)</th>
                      <th>Status</th>
                      <th>Location</th>
                      <th>Details</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.milestones.map((m, idx) => (
                      <tr key={idx}>
                        <td>{formatUtcDateTime(m.occurredAtUtc)}</td>
                        <td>{m.status}</td>
                        <td>{m.location || '—'}</td>
                        <td>{m.description}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        )}
      </div>
    </main>
  );
};
