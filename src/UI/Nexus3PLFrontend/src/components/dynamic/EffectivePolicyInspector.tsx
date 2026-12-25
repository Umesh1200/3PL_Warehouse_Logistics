import React, { useEffect, useRef, useState } from 'react';
import { EntitySchema } from '../../types/schema';
import { apiClient } from '../../services/apiClient';
import { useFacility } from '../../context/FacilityContext';
import { useAuth } from '../../context/AuthContext';
import { AppIcon } from '../common/AppIcon';
import { StatusBadge } from '../common/StatusBadge';

export interface EffectivePolicyInspectorProps {
  schema: EntitySchema;
  onClose: () => void;
}

export const EffectivePolicyInspector: React.FC<EffectivePolicyInspectorProps> = ({ schema, onClose }) => {
  const { activeFacility } = useFacility();
  const { user, isClient } = useAuth();
  const spec = schema.effectiveEndpoint;

  const [facilityId, setFacilityId] = useState(activeFacility?.id || '');
  const [clientId, setClientId] = useState(isClient ? user?.tenantId || '' : '');
  const [itemId, setItemId] = useState('');
  const [zoneId, setZoneId] = useState('');
  const [countType, setCountType] = useState('AbcVelocity');

  const [clients, setClients] = useState<any[]>([]);
  const [items, setItems] = useState<any[]>([]);
  const [zones, setZones] = useState<any[]>([]);

  const [loading, setLoading] = useState(false);
  const [result, setResult] = useState<any | null>(null);
  const [statusNote, setStatusNote] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const evalGenRef = useRef(0);
  const evalAbortRef = useRef<AbortController | null>(null);

  useEffect(() => {
    evalGenRef.current += 1;
    evalAbortRef.current?.abort();
    setFacilityId(activeFacility?.id || '');
    setClientId(isClient ? user?.tenantId || '' : '');
    setItemId('');
    setZoneId('');
    setResult(null);
    setStatusNote(null);
    setError(null);
  }, [activeFacility?.id, isClient, user?.tenantId, schema.name]);

  useEffect(() => {
    if (isClient) return;
    const ctrl = new AbortController();
    apiClient<any>('/api/v1/clients?pageSize=100', { signal: ctrl.signal })
      .then((res) => {
        if (!ctrl.signal.aborted) setClients(Array.isArray(res) ? res : res?.items || []);
      })
      .catch(() => {
        if (!ctrl.signal.aborted) setClients([]);
      });
    return () => ctrl.abort();
  }, [isClient, activeFacility?.id]);

  useEffect(() => {
    if (!facilityId || !spec?.supportsZone) {
      setZones([]);
      return;
    }
    const ctrl = new AbortController();
    apiClient<any>(`/api/v1/warehouse-zones?facilityId=${encodeURIComponent(facilityId)}&pageSize=100`, { signal: ctrl.signal })
      .then((res) => {
        if (!ctrl.signal.aborted) setZones(Array.isArray(res) ? res : res?.items || []);
      })
      .catch(() => {
        if (!ctrl.signal.aborted) setZones([]);
      });
    return () => ctrl.abort();
  }, [facilityId, spec?.supportsZone]);

  useEffect(() => {
    if (clientId && (spec?.requiresItem || schema.name === 'CycleCountPolicy' || schema.name === 'AllocationPolicy' || schema.name === 'PickingPolicy')) {
      const ctrl = new AbortController();
      apiClient<any>(`/api/v1/items?clientId=${encodeURIComponent(clientId)}&pageSize=100`, { signal: ctrl.signal })
        .then((res) => {
          if (!ctrl.signal.aborted) setItems(Array.isArray(res) ? res : res?.items || []);
        })
        .catch(() => {
          if (!ctrl.signal.aborted) setItems([]);
        });
      return () => ctrl.abort();
    }
    setItems([]);
    return undefined;
  }, [clientId, spec?.requiresItem, schema.name]);

  const handleEvaluate = async () => {
    if (!spec) return;
    const myGen = ++evalGenRef.current;
    evalAbortRef.current?.abort();
    const ctrl = new AbortController();
    evalAbortRef.current = ctrl;
    setLoading(true);
    setError(null);
    setStatusNote(null);
    setResult(null);
    try {
      const targetEndpoint = spec.endpoint.replace('{facilityId}', encodeURIComponent(facilityId));
      const qp = new URLSearchParams();
      if (facilityId && !spec.endpoint.includes('{facilityId}')) qp.set('facilityId', facilityId);
      if (clientId) qp.set('clientId', clientId);
      if (itemId) qp.set('itemId', itemId);
      if (zoneId && spec.supportsZone) qp.set('zoneId', zoneId);
      if (countType && spec.supportsCountType) qp.set('countType', countType);

      const qs = qp.toString();
      const res = await apiClient<any>(`${targetEndpoint}${qs ? `?${qs}` : ''}`, { signal: ctrl.signal });
      if (myGen !== evalGenRef.current || ctrl.signal.aborted) return;
      if (!res) {
        setStatusNote('No active database policy matched this scope (204 No Content).');
      } else {
        setResult(res);
      }
    } catch (err: any) {
      if (myGen !== evalGenRef.current || ctrl.signal.aborted || err.name === 'AbortError') return;
      if (err?.status === 404) {
        setStatusNote('No matching effective policy is configured for this scope (404 Not Found).');
      } else {
        setError(err?.data?.detail || err?.message || 'Failed to inspect effective policy.');
      }
    } finally {
      if (myGen === evalGenRef.current) {
        setLoading(false);
      }
    }
  };

  if (!spec) return null;

  const isEphemeralFallback =
    result && (result.id === '00000000-0000-0000-0000-000000000000' || !result.policyScope);

  return (
    <div className="effective-inspector" data-testid="effective-policy-inspector">
      <div className="inspector-grid">
        <div className="form-field-group">
          <label className="field-label" htmlFor="eff-facility">Facility</label>
          <input id="eff-facility" className="form-input code-font" value={facilityId} onChange={(e) => setFacilityId(e.target.value)} readOnly={Boolean(activeFacility?.id)} />
        </div>
        <div className="form-field-group">
          <label className="field-label" htmlFor="eff-client">Client {spec.requiresClient ? '*' : '(Optional)'}</label>
          <select id="eff-client" className="form-select" value={clientId} onChange={(e) => setClientId(e.target.value)} disabled={isClient}>
            <option value="">Facility Default (No Client)</option>
            {clients.map((c) => (
              <option key={c.id} value={c.id}>{c.accountCode} — {c.companyName}</option>
            ))}
          </select>
        </div>
        {(spec.requiresItem || items.length > 0) && (
          <div className="form-field-group">
            <label className="field-label" htmlFor="eff-item">Item {spec.requiresItem ? '*' : '(Optional)'}</label>
            <select id="eff-item" className="form-select" value={itemId} onChange={(e) => setItemId(e.target.value)}>
              <option value="">Any Item</option>
              {items.map((it) => (
                <option key={it.id} value={it.id}>{it.sku} — {it.description}</option>
              ))}
            </select>
          </div>
        )}
        {spec.supportsZone && (
          <div className="form-field-group">
            <label className="field-label" htmlFor="eff-zone">Zone (Optional)</label>
            <select id="eff-zone" className="form-select" value={zoneId} onChange={(e) => setZoneId(e.target.value)}>
              <option value="">All Zones</option>
              {zones.map((z) => (
                <option key={z.id} value={z.id}>{z.zoneCode} — {z.name}</option>
              ))}
            </select>
          </div>
        )}
        {spec.supportsCountType && (
          <div className="form-field-group">
            <label className="field-label" htmlFor="eff-countType">Count Type</label>
            <select id="eff-countType" className="form-select" value={countType} onChange={(e) => setCountType(e.target.value)}>
              <option value="AbcVelocity">AbcVelocity</option>
              <option value="Blind">Blind</option>
              <option value="AdHoc">AdHoc</option>
              <option value="Rotational">Rotational</option>
            </select>
          </div>
        )}
      </div>

      <div className="inspector-actions">
        <button type="button" className="btn btn-secondary" onClick={onClose}>Close</button>
        <button type="button" className="btn btn-primary" onClick={handleEvaluate} disabled={loading} data-testid="run-effective-inspection-btn">
          <AppIcon name={loading ? 'RefreshCw' : 'Eye'} size="sm" />
          <span>{loading ? 'Resolving...' : 'Resolve Effective Policy'}</span>
        </button>
      </div>

      {error && <div className="alert-notice alert-danger" role="alert">{error}</div>}
      {statusNote && <div className="alert-notice" style={{ background: '#f8fafc', border: '1px solid var(--border-subtle)' }}>{statusNote}</div>}

      {result && (
        <div className="effective-result-card" data-testid="effective-policy-result">
          <div className="effective-result-header">
            <strong>{result.name || result.ruleName || schema.title}</strong>
            <StatusBadge
              label={
                isEphemeralFallback
                  ? 'System Fallback'
                  : result.policyScope === 'ClientOverride' || result.clientId
                    ? 'Client Override'
                    : 'Facility Default'
              }
              variant={result.clientId ? 'primary' : 'info'}
            />
          </div>
          <pre className="effective-json-preview">{JSON.stringify(result, null, 2)}</pre>
        </div>
      )}

      <style>{`
        .effective-inspector { display: flex; flex-direction: column; gap: 16px; }
        .inspector-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
        @media (max-width: 640px) { .inspector-grid { grid-template-columns: 1fr; } }
        .inspector-actions { display: flex; justify-content: flex-end; gap: 10px; }
        .effective-result-card { border: 1px solid var(--border-subtle); border-radius: var(--radius-sm); padding: 14px; background: #fafbfc; }
        .effective-result-header { display: flex; align-items: center; justify-content: space-between; margin-bottom: 10px; }
        .effective-json-preview { font-size: 12px; max-height: 260px; overflow: auto; background: #0f172a; color: #e2e8f0; padding: 12px; border-radius: var(--radius-xs); }
      `}</style>
    </div>
  );
};
