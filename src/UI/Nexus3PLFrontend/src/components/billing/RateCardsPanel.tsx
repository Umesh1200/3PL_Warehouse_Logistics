import React, { useCallback, useEffect, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { rateCardsApi } from '../../services/billingApi';
import { EffectiveRateLineDto, RateCardDto, RateCardScheduleDto } from '../../types/billing';
import { formatBillingApiError, formatNullableMoney, formatUtcDate, isAbortError, normalizeEnumLabel } from '../../utils/billingFormatters';
import { BillingAlert, BillingStatusBadge, useScopeGuard, useSingleFlight } from './BillingShared';
import { Modal } from '../common/Modal';

interface RateCardsPanelProps {
  clientId: string | null;
  facilityId: string | null;
  scopeGeneration: number;
  clientCurrency?: string | null;
}

const ACTIVITY_TYPES = [
  { value: 1, label: 'InboundReceiving' },
  { value: 2, label: 'InboundInspection' },
  { value: 3, label: 'Putaway' },
  { value: 4, label: 'CrossDock' },
  { value: 10, label: 'OrderProcessing' },
  { value: 11, label: 'PickLine' },
  { value: 12, label: 'PickUnit' },
  { value: 13, label: 'PackingCarton' },
  { value: 14, label: 'PackagingMaterial' },
  { value: 15, label: 'ShippingHandling' },
  { value: 16, label: 'CarrierFreight' },
  { value: 20, label: 'ReturnProcessing' },
  { value: 21, label: 'ReturnInspection' },
  { value: 22, label: 'Restocking' },
  { value: 30, label: 'StoragePalletDay' },
  { value: 31, label: 'StorageCartonDay' },
  { value: 32, label: 'StorageCbmDay' },
  { value: 40, label: 'SpecialHandling' },
  { value: 41, label: 'KittingAndAssembly' },
  { value: 99, label: 'CustomVas' },
];

const RATE_MODELS = [
  { value: 1, label: 'PerUnit' },
  { value: 2, label: 'FlatFee' },
  { value: 3, label: 'TieredVolume' },
  { value: 4, label: 'MinimumSpend' },
];

const TIER_MODELS = [
  { value: 1, label: 'Graduated' },
  { value: 2, label: 'VolumeAllUnits' },
];

export const RateCardsPanel: React.FC<RateCardsPanelProps> = ({
  clientId,
  facilityId,
  scopeGeneration,
  clientCurrency,
}) => {
  const defaultCurrency = (clientCurrency?.trim() || 'USD').toUpperCase();
  const { isStaff, hasPermission } = useAuth();
  const canManageRates = isStaff && hasPermission('billing:manage-rates');
  const { isBusy, run } = useSingleFlight(scopeGeneration, clientId, facilityId, 'rate-cards');
  const { capture, isCurrent } = useScopeGuard(scopeGeneration, clientId, facilityId);

  const [cards, setCards] = useState<RateCardDto[]>([]);
  const [selectedCard, setSelectedCard] = useState<RateCardDto | null>(null);
  const [statusFilter, setStatusFilter] = useState('');
  const [currencyFilter, setCurrencyFilter] = useState('');
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);

  // Create RateCard modal
  const [createOpen, setCreateOpen] = useState(false);
  const [rcForm, setRcForm] = useState({ rateCardCode: '', name: '', currency: defaultCurrency, description: '' });

  // Add Schedule modal
  const [schedModalOpen, setSchedModalOpen] = useState(false);
  const [schedForm, setSchedForm] = useState({
    effectiveFromUtc: new Date().toISOString().slice(0, 10),
    effectiveToUtc: '',
    minimumMonthlySpend: '',
    notes: '',
  });

  // Add Line modal
  const [lineScheduleId, setLineScheduleId] = useState<string | null>(null);
  const [lineForm, setLineForm] = useState({
    activityType: 1,
    unitOfMeasure: 'PALLET',
    rateModel: 1,
    tierModel: 1,
    baseRate: '10',
    minimumCharge: '',
    tiers: [] as Array<{ minQuantity: string; maxQuantity: string; unitPrice: string }>,
  });

  // Expire schedule modal
  const [expireTarget, setExpireTarget] = useState<{ cardId: string; scheduleId: string } | null>(null);
  const [expireDate, setExpireDate] = useState(new Date().toISOString().slice(0, 10));

  // Effective lookup
  const [lookupActivity, setLookupActivity] = useState(1);
  const [lookupCurrency, setLookupCurrency] = useState(defaultCurrency);
  const [effectiveSchedule, setEffectiveSchedule] = useState<RateCardScheduleDto | null>(null);
  const [effectiveRate, setEffectiveRate] = useState<EffectiveRateLineDto | null>(null);

  useEffect(() => {
    setCards([]);
    setSelectedCard(null);
    setEffectiveSchedule(null);
    setEffectiveRate(null);
    setCreateOpen(false);
    setSchedModalOpen(false);
    setLineScheduleId(null);
    setExpireTarget(null);
    setRcForm((prev) => ({ ...prev, currency: defaultCurrency }));
    setLookupCurrency(defaultCurrency);
    setError(null);
    setSuccess(null);
  }, [scopeGeneration, clientId, facilityId, defaultCurrency]);

  const loadCards = useCallback(
    async (signal?: AbortSignal) => {
      if (!clientId) return;
      const snap = capture();
      setLoading(true);
      setError(null);
      try {
        const list = await rateCardsApi.list(
          {
            clientId,
            facilityId,
            status: statusFilter || undefined,
            currency: currencyFilter.trim() || undefined,
          },
          signal,
        );
        if (!isCurrent(snap)) return;
        const scoped = list.filter((c) => c.clientId === clientId);
        setCards(scoped);
        setSelectedCard((prev) => (prev ? scoped.find((c) => c.id === prev.id) ?? null : null));
      } catch (err) {
        if (isCurrent(snap) && !isAbortError(err)) setError(formatBillingApiError(err));
      } finally {
        if (isCurrent(snap)) setLoading(false);
      }
    },
    [clientId, facilityId, statusFilter, currencyFilter, capture, isCurrent],
  );

  useEffect(() => {
    const ac = new AbortController();
    void loadCards(ac.signal);
    return () => ac.abort();
  }, [clientId, facilityId, statusFilter, currencyFilter]);

  const refreshSelected = async (cardId: string) => {
    const snap = capture();
    const fresh = await rateCardsApi.getById(cardId);
    if (!isCurrent(snap) || fresh.clientId !== clientId) return;
    setSelectedCard(fresh);
    setCards((prev) => prev.map((c) => (c.id === fresh.id ? fresh : c)));
  };

  if (!clientId) {
    return (
      <div className="billing-card">
        <div className="billing-empty">Select a Client above to view and manage Rate Cards &amp; Schedules.</div>
      </div>
    );
  }

  return (
    <div className="billing-panel">
      <BillingAlert tone="error" message={error} onDismiss={() => setError(null)} />
      <BillingAlert tone="success" message={success} onDismiss={() => setSuccess(null)} />

      {/* Rate Cards List */}
      <div className="billing-card">
        <div className="billing-card-header">
          <div>
            <h2 className="billing-card-title">Commercial Rate Cards</h2>
            <p className="billing-card-subtitle">Effective-dated schedules, activity pricing lines, and volume tiers.</p>
          </div>
          <div className="billing-actions-row">
            <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => void loadCards()} disabled={loading}>
              Refresh
            </button>
            {canManageRates && (
              <button type="button" className="btn btn-primary billing-btn-sm" onClick={() => setCreateOpen(true)}>
                New Rate Card
              </button>
            )}
          </div>
        </div>

        <div className="billing-toolbar">
          <div className="form-field-group" style={{ minWidth: 160 }}>
            <label className="field-label" htmlFor="rc-status-filter">Status</label>
            <select id="rc-status-filter" className="form-select" value={statusFilter} onChange={(e) => setStatusFilter(e.target.value)}>
              <option value="">All Statuses</option>
              <option value="Draft">Draft</option>
              <option value="Active">Active</option>
              <option value="Superceded">Superceded</option>
              <option value="Archived">Archived</option>
            </select>
          </div>
          <div className="form-field-group" style={{ minWidth: 120 }}>
            <label className="field-label" htmlFor="rc-curr-filter">Currency</label>
            <input id="rc-curr-filter" className="form-input" maxLength={3} placeholder="USD / NPR" value={currencyFilter} onChange={(e) => setCurrencyFilter(e.target.value.toUpperCase())} />
          </div>
        </div>

        {cards.length === 0 ? (
          <div className="billing-empty">{loading ? 'Loading rate cards...' : 'No rate cards found for this scope.'}</div>
        ) : (
          <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Commercial rate cards table">
            <table className="billing-table">
              <thead>
                <tr>
                  <th>Code</th>
                  <th>Name</th>
                  <th>Currency</th>
                  <th>Schedules</th>
                  <th>Status</th>
                  <th>Actions</th>
                </tr>
              </thead>
              <tbody>
                {cards.map((c) => (
                  <tr key={c.id}>
                    <td><code>{c.rateCardCode}</code></td>
                    <td>{c.name}</td>
                    <td>{c.currency}</td>
                    <td className="billing-num">{c.schedules?.length ?? 0}</td>
                    <td><BillingStatusBadge status={c.status} /></td>
                    <td>
                      <button
                        type="button"
                        className="btn btn-outline billing-btn-sm"
                        onClick={() =>
                          void run(
                            () => rateCardsApi.getById(c.id),
                            (full) => setSelectedCard(full),
                            (err) => setError(formatBillingApiError(err)),
                          )
                        }
                      >
                        Inspect
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>

      {/* Selected Rate Card Detail */}
      {selectedCard && (
        <div className="billing-card">
          <div className="billing-card-header">
            <div>
              <h3 className="billing-card-title">
                {selectedCard.rateCardCode} — {selectedCard.name} ({selectedCard.currency})
              </h3>
              <p className="billing-card-subtitle">{selectedCard.description || 'No description'}</p>
            </div>
            <div className="billing-actions-row">
              <BillingStatusBadge status={selectedCard.status} />
              {canManageRates && normalizeEnumLabel(selectedCard.status) !== 'Active' && normalizeEnumLabel(selectedCard.status) !== 'Archived' && (
                <button
                  type="button"
                  className="btn btn-primary billing-btn-sm"
                  disabled={isBusy}
                  onClick={() =>
                    void run(
                      () => rateCardsApi.activate(selectedCard.id),
                      async () => {
                        setSuccess('Rate card activated.');
                        await refreshSelected(selectedCard.id);
                      },
                      (err) => setError(formatBillingApiError(err)),
                    )
                  }
                >
                  Activate
                </button>
              )}
              {canManageRates && normalizeEnumLabel(selectedCard.status) !== 'Superceded' && normalizeEnumLabel(selectedCard.status) !== 'Archived' && (
                <button
                  type="button"
                  className="btn btn-secondary billing-btn-sm"
                  disabled={isBusy}
                  onClick={() =>
                    void run(
                      () => rateCardsApi.supercede(selectedCard.id),
                      async () => {
                        setSuccess('Rate card superceded.');
                        await refreshSelected(selectedCard.id);
                      },
                      (err) => setError(formatBillingApiError(err)),
                    )
                  }
                >
                  Supercede
                </button>
              )}
              {canManageRates && normalizeEnumLabel(selectedCard.status) !== 'Archived' && (
                <button
                  type="button"
                  className="btn btn-danger billing-btn-sm"
                  disabled={isBusy}
                  onClick={() =>
                    void run(
                      () => rateCardsApi.archive(selectedCard.id),
                      async () => {
                        setSuccess('Rate card archived.');
                        await refreshSelected(selectedCard.id);
                      },
                      (err) => setError(formatBillingApiError(err)),
                    )
                  }
                >
                  Archive
                </button>
              )}
              {canManageRates && normalizeEnumLabel(selectedCard.status) !== 'Archived' && normalizeEnumLabel(selectedCard.status) !== 'Superceded' && (
                <button type="button" className="btn btn-outline billing-btn-sm" onClick={() => setSchedModalOpen(true)}>
                  Add Schedule
                </button>
              )}
            </div>
          </div>

          {selectedCard.schedules.length === 0 ? (
            <div className="billing-empty">No effective-dated schedules on this rate card.</div>
          ) : (
            <div className="outbound-form-stack">
              {selectedCard.schedules.map((s) => {
                const sLabel = normalizeEnumLabel(s.status);
                const editable = sLabel !== 'Archived' && sLabel !== 'Superceded';
                return (
                  <div key={s.id} className="billing-card billing-subcard">
                    <div className="billing-card-header">
                      <div>
                        <strong>Schedule v{s.version}</strong> &bull; {formatUtcDate(s.effectiveFromUtc)} &rarr; {s.effectiveToUtc ? formatUtcDate(s.effectiveToUtc) : 'Open'}
                        {s.minimumMonthlySpend !== null && s.minimumMonthlySpend !== undefined && (
                          <span> &bull; Min Monthly Spend: {formatNullableMoney(s.minimumMonthlySpend, s.currency)}</span>
                        )}
                      </div>
                      <div className="billing-actions-row">
                        <BillingStatusBadge status={s.status} />
                        {canManageRates && editable && sLabel !== 'Active' && (
                          <button
                            type="button"
                            className="btn btn-primary billing-btn-sm"
                            disabled={isBusy}
                            onClick={() =>
                              void run(
                                () => rateCardsApi.activateSchedule(selectedCard.id, s.id),
                                async () => {
                                  setSuccess(`Schedule v${s.version} activated.`);
                                  await refreshSelected(selectedCard.id);
                                },
                                (err) => setError(formatBillingApiError(err)),
                              )
                            }
                          >
                            Activate Schedule
                          </button>
                        )}
                        {canManageRates && editable && (
                          <>
                            <button
                              type="button"
                              className="btn btn-outline billing-btn-sm"
                              onClick={() => setLineScheduleId(s.id)}
                            >
                              Add Line
                            </button>
                            <button
                              type="button"
                              className="btn btn-secondary billing-btn-sm"
                              onClick={() => setExpireTarget({ cardId: selectedCard.id, scheduleId: s.id })}
                            >
                              Expire
                            </button>
                            <button
                              type="button"
                              className="btn btn-secondary billing-btn-sm"
                              disabled={isBusy}
                              onClick={() =>
                                void run(
                                  () => rateCardsApi.supercedeSchedule(selectedCard.id, s.id),
                                  async () => {
                                    setSuccess(`Schedule v${s.version} superceded.`);
                                    await refreshSelected(selectedCard.id);
                                  },
                                  (err) => setError(formatBillingApiError(err)),
                                )
                              }
                            >
                              Supercede
                            </button>
                          </>
                        )}
                      </div>
                    </div>

                    {s.lines.length === 0 ? (
                      <div className="billing-empty" style={{ padding: 12 }}>No pricing lines in this schedule.</div>
                    ) : (
                      <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Rate schedule pricing lines table">
                        <table className="billing-table">
                          <thead>
                            <tr>
                              <th>Activity Type</th>
                              <th>UOM</th>
                              <th>Rate Model</th>
                              <th>Tier Model</th>
                              <th>Base Rate</th>
                              <th>Min Charge</th>
                              <th>Tiers</th>
                            </tr>
                          </thead>
                          <tbody>
                            {s.lines.map((l) => (
                              <tr key={l.id}>
                                <td>{String(l.activityType)}</td>
                                <td><code>{l.unitOfMeasure}</code></td>
                                <td>{String(l.rateModel)}</td>
                                <td>{String(l.tierModel)}</td>
                                <td className="billing-num">{formatNullableMoney(l.baseRate, s.currency)}</td>
                                <td className="billing-num">{l.minimumCharge != null ? formatNullableMoney(l.minimumCharge, s.currency) : '—'}</td>
                                <td>{l.tiers?.length ? `${l.tiers.length} tier(s)` : '—'}</td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                      </div>
                    )}
                  </div>
                );
              })}
            </div>
          )}
        </div>
      )}

      {/* Effective Schedule & Rate Lookup */}
      <div className="billing-card">
        <div className="billing-card-header">
          <div>
            <h3 className="billing-card-title">Effective Schedule &amp; Rate Lookup</h3>
            <p className="billing-card-subtitle">Queries authoritative backend effective rate resolution for the active client &amp; facility scope.</p>
          </div>
        </div>
        <div className="billing-toolbar">
          <div className="form-field-group">
            <label className="field-label" htmlFor="eff-act">Activity Type</label>
            <select id="eff-act" className="form-select" value={lookupActivity} onChange={(e) => setLookupActivity(Number(e.target.value))}>
              {ACTIVITY_TYPES.map((a) => <option key={a.value} value={a.value}>{a.label}</option>)}
            </select>
          </div>
          <div className="form-field-group" style={{ maxWidth: 110 }}>
            <label className="field-label" htmlFor="eff-curr">Currency</label>
            <input id="eff-curr" className="form-input" maxLength={3} value={lookupCurrency} onChange={(e) => setLookupCurrency(e.target.value.toUpperCase())} />
          </div>
          <button
            type="button"
            className="btn btn-secondary billing-btn-sm"
            disabled={isBusy}
            onClick={() =>
              void run(
                () => rateCardsApi.getEffectiveSchedule({ clientId, facilityId, currency: lookupCurrency }),
                (res) => {
                  setEffectiveSchedule(res);
                  setEffectiveRate(null);
                },
                (err) => setError(formatBillingApiError(err)),
              )
            }
          >
            Lookup Effective Schedule
          </button>
          <button
            type="button"
            className="btn btn-primary billing-btn-sm"
            disabled={isBusy}
            onClick={() =>
              void run(
                () => rateCardsApi.getEffectiveRate({ clientId, facilityId, activityType: lookupActivity, currency: lookupCurrency }),
                (res) => {
                  setEffectiveRate(res);
                  setEffectiveSchedule(res.schedule);
                },
                (err) => setError(formatBillingApiError(err)),
              )
            }
          >
            Lookup Effective Rate
          </button>
        </div>

        {effectiveSchedule && (
          <div className="billing-kpi-row">
            <div className="billing-kpi-box">
              <div className="billing-kpi-label">Schedule Version</div>
              <div className="billing-kpi-value">v{effectiveSchedule.version} ({effectiveSchedule.currency})</div>
            </div>
            {effectiveRate && (
              <>
                <div className="billing-kpi-box">
                  <div className="billing-kpi-label">Resolved Activity Rate</div>
                  <div className="billing-kpi-value">{formatNullableMoney(effectiveRate.line.baseRate, effectiveSchedule.currency)} / {effectiveRate.line.unitOfMeasure}</div>
                </div>
                <div className="billing-kpi-box">
                  <div className="billing-kpi-label">Model</div>
                  <div className="billing-kpi-value">{String(effectiveRate.line.rateModel)}</div>
                </div>
              </>
            )}
          </div>
        )}
      </div>

      {/* Create RateCard Modal */}
      <Modal isOpen={createOpen} onClose={() => setCreateOpen(false)} title="Create Rate Card">
        <form
          onSubmit={(e) => {
            e.preventDefault();
            void run(
              () =>
                rateCardsApi.create({
                  clientId,
                  rateCardCode: rcForm.rateCardCode.trim(),
                  name: rcForm.name.trim(),
                  currency: rcForm.currency.trim().toUpperCase(),
                  defaultFacilityId: facilityId,
                  description: rcForm.description.trim() || null,
                }),
              (created) => {
                setCreateOpen(false);
                setSelectedCard(created);
                setSuccess(`Rate card ${created.rateCardCode} created.`);
                void loadCards();
              },
              (err) => setError(formatBillingApiError(err)),
            );
          }}
          className="outbound-form-stack"
        >
          <div className="billing-grid-2">
            <div className="form-field-group">
              <label className="field-label" htmlFor="new-rc-code">Rate Card Code *</label>
              <input id="new-rc-code" className="form-input" value={rcForm.rateCardCode} onChange={(e) => setRcForm({ ...rcForm, rateCardCode: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="new-rc-curr">Currency *</label>
              <input id="new-rc-curr" className="form-input" maxLength={3} value={rcForm.currency} onChange={(e) => setRcForm({ ...rcForm, currency: e.target.value.toUpperCase() })} required />
            </div>
          </div>
          <div className="form-field-group">
            <label className="field-label" htmlFor="new-rc-name">Name *</label>
            <input id="new-rc-name" className="form-input" value={rcForm.name} onChange={(e) => setRcForm({ ...rcForm, name: e.target.value })} required />
          </div>
          <div className="form-field-group">
            <label className="field-label" htmlFor="new-rc-desc">Description</label>
            <input id="new-rc-desc" className="form-input" value={rcForm.description} onChange={(e) => setRcForm({ ...rcForm, description: e.target.value })} />
          </div>
          <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
            <button type="button" className="btn btn-secondary" onClick={() => setCreateOpen(false)}>Cancel</button>
            <button type="submit" className="btn btn-primary" disabled={isBusy}>Create</button>
          </div>
        </form>
      </Modal>

      {/* Add Schedule Modal */}
      <Modal isOpen={schedModalOpen} onClose={() => setSchedModalOpen(false)} title="Add Effective-Dated Schedule">
        <form
          onSubmit={(e) => {
            e.preventDefault();
            if (!selectedCard) return;
            void run(
              () =>
                rateCardsApi.addSchedule(selectedCard.id, {
                  facilityId,
                  effectiveFromUtc: `${schedForm.effectiveFromUtc}T00:00:00Z`,
                  effectiveToUtc: schedForm.effectiveToUtc ? `${schedForm.effectiveToUtc}T23:59:59Z` : null,
                  minimumMonthlySpend: schedForm.minimumMonthlySpend ? Number(schedForm.minimumMonthlySpend) : null,
                  notes: schedForm.notes.trim() || null,
                }),
              async () => {
                setSchedModalOpen(false);
                setSuccess('Schedule added.');
                await refreshSelected(selectedCard.id);
              },
              (err) => setError(formatBillingApiError(err)),
            );
          }}
          className="outbound-form-stack"
        >
          <div className="billing-grid-2">
            <div className="form-field-group">
              <label className="field-label" htmlFor="sched-from">Effective From (UTC) *</label>
              <input id="sched-from" type="date" className="form-input" value={schedForm.effectiveFromUtc} onChange={(e) => setSchedForm({ ...schedForm, effectiveFromUtc: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="sched-to">Effective To (UTC)</label>
              <input id="sched-to" type="date" className="form-input" value={schedForm.effectiveToUtc} onChange={(e) => setSchedForm({ ...schedForm, effectiveToUtc: e.target.value })} />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="sched-min">Minimum Monthly Spend</label>
              <input id="sched-min" type="number" step="0.01" className="form-input" value={schedForm.minimumMonthlySpend} onChange={(e) => setSchedForm({ ...schedForm, minimumMonthlySpend: e.target.value })} />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="sched-notes">Notes</label>
              <input id="sched-notes" className="form-input" value={schedForm.notes} onChange={(e) => setSchedForm({ ...schedForm, notes: e.target.value })} />
            </div>
          </div>
          <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
            <button type="button" className="btn btn-secondary" onClick={() => setSchedModalOpen(false)}>Cancel</button>
            <button type="submit" className="btn btn-primary" disabled={isBusy}>Add Schedule</button>
          </div>
        </form>
      </Modal>

      {/* Add Line Modal */}
      <Modal isOpen={Boolean(lineScheduleId)} onClose={() => setLineScheduleId(null)} title="Add Pricing Line">
        <form
          onSubmit={(e) => {
            e.preventDefault();
            if (!selectedCard || !lineScheduleId) return;
            void run(
              () =>
                rateCardsApi.addLine(selectedCard.id, lineScheduleId, {
                  activityType: Number(lineForm.activityType),
                  unitOfMeasure: lineForm.unitOfMeasure.trim().toUpperCase(),
                  rateModel: Number(lineForm.rateModel),
                  tierModel: Number(lineForm.tierModel),
                  baseRate: Number(lineForm.baseRate),
                  minimumCharge: lineForm.minimumCharge ? Number(lineForm.minimumCharge) : null,
                  tiers: lineForm.tiers.map((t, idx) => ({
                    tierIndex: idx + 1,
                    minQuantity: Number(t.minQuantity),
                    maxQuantity: t.maxQuantity ? Number(t.maxQuantity) : null,
                    unitPrice: Number(t.unitPrice),
                  })),
                }),
              async () => {
                setLineScheduleId(null);
                setSuccess('Pricing line added.');
                await refreshSelected(selectedCard.id);
              },
              (err) => setError(formatBillingApiError(err)),
            );
          }}
          className="outbound-form-stack"
        >
          <div className="billing-grid-2">
            <div className="form-field-group">
              <label className="field-label" htmlFor="line-act">Activity Type</label>
              <select id="line-act" className="form-select" value={lineForm.activityType} onChange={(e) => setLineForm({ ...lineForm, activityType: Number(e.target.value) })}>
                {ACTIVITY_TYPES.map((a) => <option key={a.value} value={a.value}>{a.label}</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="line-uom">Unit of Measure *</label>
              <input id="line-uom" className="form-input" value={lineForm.unitOfMeasure} onChange={(e) => setLineForm({ ...lineForm, unitOfMeasure: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="line-rm">Rate Model</label>
              <select id="line-rm" className="form-select" value={lineForm.rateModel} onChange={(e) => setLineForm({ ...lineForm, rateModel: Number(e.target.value) })}>
                {RATE_MODELS.map((m) => <option key={m.value} value={m.value}>{m.label}</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="line-tm">Tier Model</label>
              <select id="line-tm" className="form-select" value={lineForm.tierModel} onChange={(e) => setLineForm({ ...lineForm, tierModel: Number(e.target.value) })}>
                {TIER_MODELS.map((m) => <option key={m.value} value={m.value}>{m.label}</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="line-rate">Base Rate *</label>
              <input id="line-rate" type="number" step="0.0001" className="form-input" value={lineForm.baseRate} onChange={(e) => setLineForm({ ...lineForm, baseRate: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="line-min">Minimum Charge</label>
              <input id="line-min" type="number" step="0.01" className="form-input" value={lineForm.minimumCharge} onChange={(e) => setLineForm({ ...lineForm, minimumCharge: e.target.value })} />
            </div>
          </div>
          <div>
            <button
              type="button"
              className="btn btn-secondary billing-btn-sm"
              onClick={() => setLineForm({ ...lineForm, tiers: [...lineForm.tiers, { minQuantity: '0', maxQuantity: '', unitPrice: lineForm.baseRate }] })}
            >
              + Add Tier
            </button>
          </div>
          {lineForm.tiers.map((t, i) => (
            <div key={i} className="billing-grid-3">
              <input type="number" step="0.01" className="form-input" placeholder="Min Qty" value={t.minQuantity} onChange={(e) => { const next = [...lineForm.tiers]; next[i].minQuantity = e.target.value; setLineForm({ ...lineForm, tiers: next }); }} />
              <input type="number" step="0.01" className="form-input" placeholder="Max Qty" value={t.maxQuantity} onChange={(e) => { const next = [...lineForm.tiers]; next[i].maxQuantity = e.target.value; setLineForm({ ...lineForm, tiers: next }); }} />
              <input type="number" step="0.0001" className="form-input" placeholder="Unit Price" value={t.unitPrice} onChange={(e) => { const next = [...lineForm.tiers]; next[i].unitPrice = e.target.value; setLineForm({ ...lineForm, tiers: next }); }} />
            </div>
          ))}
          <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
            <button type="button" className="btn btn-secondary" onClick={() => setLineScheduleId(null)}>Cancel</button>
            <button type="submit" className="btn btn-primary" disabled={isBusy}>Add Line</button>
          </div>
        </form>
      </Modal>

      {/* Expire Schedule Modal */}
      <Modal isOpen={Boolean(expireTarget)} onClose={() => setExpireTarget(null)} title="Expire Schedule">
        <form
          onSubmit={(e) => {
            e.preventDefault();
            if (!expireTarget) return;
            void run(
              () => rateCardsApi.expireSchedule(expireTarget.cardId, expireTarget.scheduleId, `${expireDate}T23:59:59Z`),
              async () => {
                setExpireTarget(null);
                setSuccess('Schedule expiration updated.');
                await refreshSelected(expireTarget.cardId);
              },
              (err) => setError(formatBillingApiError(err)),
            );
          }}
          className="outbound-form-stack"
        >
          <div className="form-field-group">
            <label className="field-label" htmlFor="expire-dt">Expired At (UTC) *</label>
            <input id="expire-dt" type="date" className="form-input" value={expireDate} onChange={(e) => setExpireDate(e.target.value)} required />
          </div>
          <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
            <button type="button" className="btn btn-secondary" onClick={() => setExpireTarget(null)}>Cancel</button>
            <button type="submit" className="btn btn-primary" disabled={isBusy}>Expire</button>
          </div>
        </form>
      </Modal>
    </div>
  );
};
