import React, { useCallback, useEffect, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { useOptionalFacility } from '../../context/FacilityContext';
import { PermissionGuard } from '../../components/auth/PermissionGuard';
import { carriersApi, carrierRateAgreementsApi, shippingZonesApi } from '../../services/carriersApi';
import {
  CarrierMasterDto,
  CarrierRateAgreementDto,
  CarrierRateResolutionResult,
  ShippingZoneDto,
} from '../../types/carriers';
import { formatBillingApiError, formatNullableMoney, formatUtcDate, normalizeEnumLabel } from '../../utils/billingFormatters';
import { BillingAlert, BillingStatusBadge } from '../../components/billing/BillingShared';
import { Modal } from '../../components/common/Modal';
import '../../styles/billing.css';

type CarrierTab = 'carriers' | 'zones' | 'agreements' | 'quote';

const CARRIER_MODES = [
  { value: 1, label: 'Parcel' },
  { value: 2, label: 'Courier' },
  { value: 3, label: 'FreightLtl' },
  { value: 4, label: 'FreightFtl' },
  { value: 5, label: 'AirCargo' },
  { value: 6, label: 'Ocean' },
  { value: 99, label: 'MultiModal' },
];

const INTEGRATION_MODES = [
  { value: 1, label: 'Simulated' },
  { value: 2, label: 'ManualLabel' },
];

const SERVICE_LEVELS = [
  { value: 1, label: 'StandardGround' },
  { value: 2, label: 'NextDayAir' },
  { value: 3, label: 'SecondDayAir' },
  { value: 4, label: 'PriorityOvernight' },
  { value: 5, label: 'FreightLTL' },
  { value: 6, label: 'FreightFTL' },
  { value: 7, label: 'CustomerPickup' },
];

const ZONE_TYPES = [
  { value: 1, label: 'Domestic' },
  { value: 2, label: 'Regional' },
  { value: 3, label: 'International' },
  { value: 4, label: 'Metro' },
  { value: 5, label: 'Remote' },
];

export const CarrierMasterAdminPage: React.FC = () => {
  const { isStaff, hasAnyPermission } = useAuth();
  const facilityCtx = useOptionalFacility();
  const activeFacility = facilityCtx?.activeFacility ?? null;

  const canMutate = isStaff && hasAnyPermission(['dispatch:manage-runs', 'billing:manage-rates', 'global:compliance:manage']);

  const [activeTab, setActiveTab] = useState<CarrierTab>('carriers');
  const [carriers, setCarriers] = useState<CarrierMasterDto[]>([]);
  const [selectedCarrier, setSelectedCarrier] = useState<CarrierMasterDto | null>(null);
  const [zones, setZones] = useState<ShippingZoneDto[]>([]);
  const [selectedZone, setSelectedZone] = useState<ShippingZoneDto | null>(null);
  const [agreements, setAgreements] = useState<CarrierRateAgreementDto[]>([]);

  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);

  // Create Carrier Modal
  const [carrierModalOpen, setCarrierModalOpen] = useState(false);
  const [carrierForm, setCarrierForm] = useState({
    carrierCode: '',
    name: '',
    countryCode: '',
    mode: 1,
    integrationMode: 1,
    defaultCurrencyCode: 'USD',
    scacCode: '',
  });

  // Add Service Modal
  const [serviceModalOpen, setServiceModalOpen] = useState(false);
  const [serviceForm, setServiceForm] = useState({
    serviceCode: '',
    serviceName: '',
    serviceLevel: 1,
    transitDaysMin: '1',
    transitDaysMax: '3',
    isGuaranteed: false,
  });

  // Create Zone Modal
  const [zoneModalOpen, setZoneModalOpen] = useState(false);
  const [zoneForm, setZoneForm] = useState({
    zoneCode: '',
    name: '',
    countryCode: activeFacility?.countryCode || 'US',
    zoneType: 1,
    carrierMasterId: '',
    defaultTransitDays: '2',
  });

  // Add Zone Rule Modal
  const [ruleModalOpen, setRuleModalOpen] = useState(false);
  const [ruleForm, setRuleForm] = useState({
    destinationCountryCode: activeFacility?.countryCode || 'US',
    destinationStateOrProvince: '',
    postalCodePrefix: '',
    destinationCity: '',
    priority: '10',
  });

  // Create Agreement Modal
  const [agreeModalOpen, setAgreeModalOpen] = useState(false);
  const [agreeForm, setAgreeForm] = useState({
    carrierMasterId: '',
    carrierCode: '',
    agreementCode: '',
    name: '',
    shippingZoneId: '',
    carrierServiceLevel: '',
    baseRate: '10',
    currency: 'USD',
    unitOfMeasure: 'KG',
    minimumCharge: '',
    dimensionalWeightDivisor: '',
    effectiveFromUtc: new Date().toISOString().slice(0, 10),
  });

  // Quote resolution preview
  const [quoteForm, setQuoteForm] = useState({
    carrierCode: '',
    destinationCountryCode: activeFacility?.countryCode || 'US',
    destinationStateOrProvince: '',
    destinationPostalCode: '',
    destinationCity: '',
    weightKg: '5',
  });
  const [quoteResult, setQuoteResult] = useState<CarrierRateResolutionResult | null>(null);

  const loadAll = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const [cList, zList, aList] = await Promise.all([
        carriersApi.list({ facilityId: activeFacility?.id ?? null }),
        shippingZonesApi.list({ originFacilityId: activeFacility?.id ?? null }),
        carrierRateAgreementsApi.list({ facilityId: activeFacility?.id ?? null }),
      ]);
      setCarriers(cList);
      setZones(zList);
      setAgreements(aList);
      setSelectedCarrier((prev) => (prev ? cList.find((c) => c.id === prev.id) ?? cList[0] ?? null : cList[0] ?? null));
      setSelectedZone((prev) => (prev ? zList.find((z) => z.id === prev.id) ?? zList[0] ?? null : zList[0] ?? null));
    } catch (err) {
      setError(formatBillingApiError(err));
    } finally {
      setLoading(false);
    }
  }, [activeFacility?.id]);

  useEffect(() => {
    void loadAll();
  }, [loadAll]);

  const handleCreateCarrier = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const created = await carriersApi.create({
        carrierCode: carrierForm.carrierCode.trim(),
        name: carrierForm.name.trim(),
        countryCode: carrierForm.countryCode.trim() || null,
        facilityId: activeFacility?.id ?? null,
        mode: Number(carrierForm.mode),
        integrationMode: Number(carrierForm.integrationMode),
        defaultCurrencyCode: carrierForm.defaultCurrencyCode.trim().toUpperCase(),
        scacCode: carrierForm.scacCode.trim() || null,
      });
      setCarrierModalOpen(false);
      setCarrierForm({ carrierCode: '', name: '', countryCode: '', mode: 1, integrationMode: 1, defaultCurrencyCode: 'USD', scacCode: '' });
      setSuccess(`Carrier ${created.carrierCode} created in Draft.`);
      await loadAll();
      setSelectedCarrier(created);
    } catch (err) {
      setError(formatBillingApiError(err));
    } finally {
      setBusy(false);
    }
  };

  const handleCreateZone = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const created = await shippingZonesApi.create({
        zoneCode: zoneForm.zoneCode.trim(),
        name: zoneForm.name.trim(),
        countryCode: zoneForm.countryCode.trim().toUpperCase(),
        zoneType: Number(zoneForm.zoneType),
        carrierMasterId: zoneForm.carrierMasterId || null,
        originFacilityId: activeFacility?.id ?? null,
        defaultTransitDays: zoneForm.defaultTransitDays ? Number(zoneForm.defaultTransitDays) : null,
      });
      setZoneModalOpen(false);
      setSuccess(`Shipping zone ${created.zoneCode} created.`);
      await loadAll();
      setSelectedZone(created);
    } catch (err) {
      setError(formatBillingApiError(err));
    } finally {
      setBusy(false);
    }
  };

  const handleCreateAgreement = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const selectedC = carriers.find((c) => c.id === agreeForm.carrierMasterId);
      const created = await carrierRateAgreementsApi.create({
        carrierMasterId: agreeForm.carrierMasterId || null,
        carrierCode: selectedC?.carrierCode || agreeForm.carrierCode.trim(),
        agreementCode: agreeForm.agreementCode.trim(),
        name: agreeForm.name.trim(),
        shippingZoneId: agreeForm.shippingZoneId || null,
        carrierServiceLevel: agreeForm.carrierServiceLevel ? Number(agreeForm.carrierServiceLevel) : null,
        facilityId: activeFacility?.id ?? null,
        baseRate: Number(agreeForm.baseRate),
        currency: agreeForm.currency.trim().toUpperCase(),
        unitOfMeasure: agreeForm.unitOfMeasure,
        minimumCharge: agreeForm.minimumCharge ? Number(agreeForm.minimumCharge) : null,
        dimensionalWeightDivisor: agreeForm.dimensionalWeightDivisor ? Number(agreeForm.dimensionalWeightDivisor) : null,
        effectiveFromUtc: `${agreeForm.effectiveFromUtc}T00:00:00Z`,
      });
      setAgreeModalOpen(false);
      setSuccess(`Carrier rate agreement ${created.agreementCode} created.`);
      await loadAll();
    } catch (err) {
      setError(formatBillingApiError(err));
    } finally {
      setBusy(false);
    }
  };

  if (!isStaff) {
    return (
      <div className="forbidden-card" role="alert">
        <h2>403 Forbidden</h2>
        <p>Carrier, Zone & Rate Master administration is restricted to authorized Staff.</p>
      </div>
    );
  }

  return (
    <PermissionGuard requiredPermissions={['dispatch:view', 'billing:view', 'billing:manage-rates']}>
      <div className="billing-workbench" data-testid="carrier-master-admin">
        <div className="billing-card">
          <div className="billing-card-header">
            <div>
              <h2 className="billing-card-title">Carrier, Service, Zone &amp; Rate Masters (MDM-4.1)</h2>
              <p className="billing-card-subtitle">
                Dynamic carrier/service configuration, geographic shipping zones, buy-side carrier rate agreements, and adapter resolution. External commercial connectors remain gated under MDM-5.2.
              </p>
            </div>
            <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => void loadAll()} disabled={loading}>
              Refresh
            </button>
          </div>
        </div>

        <BillingAlert tone="error" message={error} onDismiss={() => setError(null)} />
        <BillingAlert tone="success" message={success} onDismiss={() => setSuccess(null)} />

        <div className="billing-tabs" role="tablist" aria-label="Carrier master sections">
          <button type="button" role="tab" aria-selected={activeTab === 'carriers'} className={`billing-tab-btn ${activeTab === 'carriers' ? 'active' : ''}`} onClick={() => setActiveTab('carriers')}>
            Carriers &amp; Services ({carriers.length})
          </button>
          <button type="button" role="tab" aria-selected={activeTab === 'zones'} className={`billing-tab-btn ${activeTab === 'zones' ? 'active' : ''}`} onClick={() => setActiveTab('zones')}>
            Shipping Zones &amp; Rules ({zones.length})
          </button>
          <button type="button" role="tab" aria-selected={activeTab === 'agreements'} className={`billing-tab-btn ${activeTab === 'agreements' ? 'active' : ''}`} onClick={() => setActiveTab('agreements')}>
            Carrier Rate Agreements ({agreements.length})
          </button>
          <button type="button" role="tab" aria-selected={activeTab === 'quote'} className={`billing-tab-btn ${activeTab === 'quote' ? 'active' : ''}`} onClick={() => setActiveTab('quote')}>
            Dynamic Quote &amp; Zone Resolution
          </button>
        </div>

        {activeTab === 'carriers' && (
          <div className="billing-panel">
            <div className="billing-card">
              <div className="billing-card-header">
                <h3 className="billing-card-title">Carrier Masters</h3>
                {canMutate && (
                  <button type="button" className="btn btn-primary billing-btn-sm" onClick={() => setCarrierModalOpen(true)}>
                    New Carrier
                  </button>
                )}
              </div>
              {carriers.length === 0 ? (
                <div className="billing-empty">{loading ? 'Loading carriers...' : 'No carriers found.'}</div>
              ) : (
                <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Carriers table">
                  <table className="billing-table">
                    <thead>
                      <tr>
                        <th>Code</th>
                        <th>Name</th>
                        <th>Mode</th>
                        <th>Integration</th>
                        <th>Country</th>
                        <th>Currency</th>
                        <th>Status</th>
                        <th>Actions</th>
                      </tr>
                    </thead>
                    <tbody>
                      {carriers.map((c) => {
                        const st = normalizeEnumLabel(c.status);
                        return (
                          <tr key={c.id} style={selectedCarrier?.id === c.id ? { background: 'var(--ds-accent-primary-soft, #eff6ff)' } : undefined}>
                            <td><code>{c.carrierCode}</code></td>
                            <td>{c.name}</td>
                            <td>{normalizeEnumLabel(c.mode)}</td>
                            <td>{normalizeEnumLabel(c.integrationMode)}</td>
                            <td>{c.countryCode || 'Global'}</td>
                            <td>{c.defaultCurrencyCode}</td>
                            <td><BillingStatusBadge status={c.status} /></td>
                            <td>
                              <div className="billing-actions-row">
                                <button type="button" className="btn btn-outline billing-btn-sm" onClick={() => setSelectedCarrier(c)}>Detail</button>
                                {canMutate && st !== 'Active' && st !== 'Retired' && (
                                  <button type="button" className="btn btn-primary billing-btn-sm" disabled={busy} onClick={async () => {
                                    setBusy(true);
                                    try {
                                      await carriersApi.activate(c.id);
                                      setSuccess(`Carrier ${c.carrierCode} activated.`);
                                      await loadAll();
                                    } catch (err) { setError(formatBillingApiError(err)); } finally { setBusy(false); }
                                  }}>
                                    Activate
                                  </button>
                                )}
                                {canMutate && st === 'Active' && (
                                  <button type="button" className="btn btn-secondary billing-btn-sm" disabled={busy} onClick={async () => {
                                    setBusy(true);
                                    try {
                                      await carriersApi.suspend(c.id, 'Suspended via admin UI');
                                      setSuccess(`Carrier ${c.carrierCode} suspended.`);
                                      await loadAll();
                                    } catch (err) { setError(formatBillingApiError(err)); } finally { setBusy(false); }
                                  }}>
                                    Suspend
                                  </button>
                                )}
                              </div>
                            </td>
                          </tr>
                        );
                      })}
                    </tbody>
                  </table>
                </div>
              )}
            </div>

            {selectedCarrier && (
              <div className="billing-card">
                <div className="billing-card-header">
                  <h4 className="billing-card-title">Services — {selectedCarrier.carrierCode}</h4>
                  {canMutate && normalizeEnumLabel(selectedCarrier.status) !== 'Retired' && (
                    <button type="button" className="btn btn-outline billing-btn-sm" onClick={() => setServiceModalOpen(true)}>
                      Add Service
                    </button>
                  )}
                </div>
                {selectedCarrier.services.length === 0 ? (
                  <div className="billing-empty">No carrier services configured.</div>
                ) : (
                  <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Carrier services table">
                    <table className="billing-table">
                      <thead>
                        <tr>
                          <th>Code</th>
                          <th>Name</th>
                          <th>Service Level</th>
                          <th>Transit Days</th>
                          <th>Guaranteed</th>
                          <th>Status</th>
                        </tr>
                      </thead>
                      <tbody>
                        {selectedCarrier.services.map((s) => (
                          <tr key={s.id}>
                            <td><code>{s.serviceCode}</code></td>
                            <td>{s.serviceName}</td>
                            <td>{normalizeEnumLabel(s.serviceLevel)}</td>
                            <td>{s.transitDaysMin}–{s.transitDaysMax}d</td>
                            <td>{s.isGuaranteed ? 'Yes' : 'No'}</td>
                            <td><BillingStatusBadge status={s.isActive ? 'Active' : 'Archived'} /></td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </div>
            )}
          </div>
        )}

        {activeTab === 'zones' && (
          <div className="billing-panel">
            <div className="billing-card">
              <div className="billing-card-header">
                <h3 className="billing-card-title">Shipping Zones</h3>
                {canMutate && (
                  <button type="button" className="btn btn-primary billing-btn-sm" onClick={() => setZoneModalOpen(true)}>
                    New Zone
                  </button>
                )}
              </div>
              {zones.length === 0 ? (
                <div className="billing-empty">{loading ? 'Loading zones...' : 'No shipping zones configured.'}</div>
              ) : (
                <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Shipping zones table">
                  <table className="billing-table">
                    <thead>
                      <tr>
                        <th>Zone Code</th>
                        <th>Name</th>
                        <th>Country</th>
                        <th>Type</th>
                        <th>Transit Days</th>
                        <th>Rules</th>
                        <th>Status</th>
                        <th>Actions</th>
                      </tr>
                    </thead>
                    <tbody>
                      {zones.map((z) => (
                        <tr key={z.id} style={selectedZone?.id === z.id ? { background: 'var(--ds-accent-primary-soft, #eff6ff)' } : undefined}>
                          <td><code>{z.zoneCode}</code></td>
                          <td>{z.name}</td>
                          <td>{z.countryCode}</td>
                          <td>{normalizeEnumLabel(z.zoneType)}</td>
                          <td>{z.defaultTransitDays ?? '—'}</td>
                          <td>{z.rules.length}</td>
                          <td><BillingStatusBadge status={z.isActive ? 'Active' : 'Archived'} /></td>
                          <td>
                            <button type="button" className="btn btn-outline billing-btn-sm" onClick={() => setSelectedZone(z)}>
                              Manage Rules
                            </button>
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </div>

            {selectedZone && (
              <div className="billing-card">
                <div className="billing-card-header">
                  <h4 className="billing-card-title">Zone Rules — {selectedZone.zoneCode}</h4>
                  {canMutate && (
                    <button type="button" className="btn btn-outline billing-btn-sm" onClick={() => {
                      setRuleForm((prev) => ({ ...prev, destinationCountryCode: selectedZone.countryCode }));
                      setRuleModalOpen(true);
                    }}>
                      Add Rule
                    </button>
                  )}
                </div>
                {selectedZone.rules.length === 0 ? (
                  <div className="billing-empty">No geographic rules defined for this zone.</div>
                ) : (
                  <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Zone rules table">
                    <table className="billing-table">
                      <thead>
                        <tr>
                          <th>Dest Country</th>
                          <th>State / Province</th>
                          <th>City</th>
                          <th>Postal Prefix</th>
                          <th>Priority</th>
                        </tr>
                      </thead>
                      <tbody>
                        {selectedZone.rules.map((r) => (
                          <tr key={r.id}>
                            <td>{r.destinationCountryCode}</td>
                            <td>{r.destinationStateOrProvince || '—'}</td>
                            <td>{r.destinationCity || '—'}</td>
                            <td>{r.postalCodePrefix || (r.postalCodeRangeStart ? `${r.postalCodeRangeStart}–${r.postalCodeRangeEnd}` : '—')}</td>
                            <td>{r.priority}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </div>
            )}
          </div>
        )}

        {activeTab === 'agreements' && (
          <div className="billing-panel">
            <div className="billing-card">
              <div className="billing-card-header">
                <h3 className="billing-card-title">Carrier Rate Agreements</h3>
                {canMutate && (
                  <button type="button" className="btn btn-primary billing-btn-sm" onClick={() => {
                    setAgreeForm((prev) => ({
                      ...prev,
                      carrierMasterId: selectedCarrier?.id || carriers[0]?.id || '',
                      carrierCode: selectedCarrier?.carrierCode || carriers[0]?.carrierCode || '',
                      carrierServiceLevel: '',
                      currency: selectedCarrier?.defaultCurrencyCode || carriers[0]?.defaultCurrencyCode || 'USD',
                    }));
                    setAgreeModalOpen(true);
                  }}>
                    New Rate Agreement
                  </button>
                )}
              </div>
              {agreements.length === 0 ? (
                <div className="billing-empty">{loading ? 'Loading agreements...' : 'No carrier rate agreements found.'}</div>
              ) : (
                <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Carrier rate agreements table">
                  <table className="billing-table">
                    <thead>
                      <tr>
                        <th>Agreement</th>
                        <th>Carrier</th>
                        <th>Service Level</th>
                        <th>Base Rate</th>
                        <th>Min Charge</th>
                        <th>Effective</th>
                        <th>Status</th>
                      </tr>
                    </thead>
                    <tbody>
                      {agreements.map((a) => (
                        <tr key={a.id}>
                          <td><code>{a.agreementCode}</code> — {a.name}</td>
                          <td><code>{a.carrierCode}</code></td>
                          <td>{a.carrierServiceLevel ? normalizeEnumLabel(a.carrierServiceLevel) : 'All'}</td>
                          <td className="billing-num">{formatNullableMoney(a.baseRate, a.currency)} / {a.unitOfMeasure}</td>
                          <td className="billing-num">{a.minimumCharge != null ? formatNullableMoney(a.minimumCharge, a.currency) : '—'}</td>
                          <td>{formatUtcDate(a.effectiveFromUtc)}</td>
                          <td><BillingStatusBadge status={a.isActive ? 'Active' : 'Archived'} /></td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </div>
          </div>
        )}

        {activeTab === 'quote' && (
          <div className="billing-panel">
            <div className="billing-card">
              <div className="billing-card-header">
                <h3 className="billing-card-title">Dynamic Carrier, Zone &amp; Rate Resolution</h3>
              </div>
              <div className="billing-grid-3" style={{ marginBottom: 12 }}>
                <div className="form-field-group">
                  <label className="field-label" htmlFor="q-carrier">Carrier (Optional)</label>
                  <select id="q-carrier" className="form-select" value={quoteForm.carrierCode} onChange={(e) => setQuoteForm({ ...quoteForm, carrierCode: e.target.value })}>
                    <option value="">All Active Carriers</option>
                    {carriers.filter((c) => c.isActive).map((c) => (
                      <option key={c.id} value={c.carrierCode}>{c.carrierCode} — {c.name}</option>
                    ))}
                  </select>
                </div>
                <div className="form-field-group">
                  <label className="field-label" htmlFor="q-country">Destination Country *</label>
                  <input id="q-country" className="form-input" maxLength={2} value={quoteForm.destinationCountryCode} onChange={(e) => setQuoteForm({ ...quoteForm, destinationCountryCode: e.target.value.toUpperCase() })} />
                </div>
                <div className="form-field-group">
                  <label className="field-label" htmlFor="q-postal">Postal Code</label>
                  <input id="q-postal" className="form-input" value={quoteForm.destinationPostalCode} onChange={(e) => setQuoteForm({ ...quoteForm, destinationPostalCode: e.target.value })} />
                </div>
                <div className="form-field-group">
                  <label className="field-label" htmlFor="q-state">State / Province</label>
                  <input id="q-state" className="form-input" value={quoteForm.destinationStateOrProvince} onChange={(e) => setQuoteForm({ ...quoteForm, destinationStateOrProvince: e.target.value })} />
                </div>
                <div className="form-field-group">
                  <label className="field-label" htmlFor="q-city">City</label>
                  <input id="q-city" className="form-input" value={quoteForm.destinationCity} onChange={(e) => setQuoteForm({ ...quoteForm, destinationCity: e.target.value })} />
                </div>
                <div className="form-field-group">
                  <label className="field-label" htmlFor="q-weight">Weight (KG) *</label>
                  <input id="q-weight" type="number" step="0.01" min="0.01" className="form-input" value={quoteForm.weightKg} onChange={(e) => setQuoteForm({ ...quoteForm, weightKg: e.target.value })} />
                </div>
              </div>
              <button type="button" className="btn btn-primary" disabled={busy} onClick={async () => {
                setBusy(true);
                setError(null);
                try {
                  const res = await carriersApi.resolveQuote({
                    carrierCode: quoteForm.carrierCode || null,
                    facilityId: activeFacility?.id ?? null,
                    destinationCountryCode: quoteForm.destinationCountryCode,
                    destinationStateOrProvince: quoteForm.destinationStateOrProvince || null,
                    destinationPostalCode: quoteForm.destinationPostalCode || null,
                    destinationCity: quoteForm.destinationCity || null,
                    weightKg: Number(quoteForm.weightKg),
                  });
                  setQuoteResult(res);
                } catch (err) {
                  setError(formatBillingApiError(err));
                } finally {
                  setBusy(false);
                }
              }}>
                Resolve Quotes
              </button>

              {quoteResult && (
                <div style={{ marginTop: 16 }}>
                  <p style={{ fontSize: '0.875rem', marginBottom: 8 }}>
                    Resolved Zone: <strong>{quoteResult.resolvedZone ? `${quoteResult.resolvedZone.zoneCode} (${quoteResult.resolvedZone.zoneName})` : 'None matched'}</strong>
                  </p>
                  <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Resolved quotes table">
                    <table className="billing-table">
                      <thead>
                        <tr>
                          <th>Carrier</th>
                          <th>Service</th>
                          <th>Zone</th>
                          <th>Agreement</th>
                          <th>Total</th>
                          <th>Transit</th>
                        </tr>
                      </thead>
                      <tbody>
                        {quoteResult.quotes.map((q, idx) => (
                          <tr key={`${q.carrierCode}-${q.serviceCode}-${idx}`}>
                            <td><code>{q.carrierCode}</code></td>
                            <td>{q.serviceName} ({normalizeEnumLabel(q.serviceLevel)})</td>
                            <td>{q.resolvedZoneCode || '—'}</td>
                            <td>{q.agreementCode ? <code>{q.agreementCode}</code> : 'Simulated Fallback'}</td>
                            <td className="billing-num"><strong>{formatNullableMoney(q.totalAmount, q.currency)}</strong></td>
                            <td>{q.estimatedDeliveryDays}d</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                </div>
              )}
            </div>
          </div>
        )}

        {/* Create Carrier Modal */}
        <Modal isOpen={carrierModalOpen} onClose={() => setCarrierModalOpen(false)} title="Create Carrier Master">
          <form onSubmit={(e) => void handleCreateCarrier(e)} className="outbound-form-stack">
            <div className="billing-grid-2">
              <div className="form-field-group">
                <label className="field-label" htmlFor="cm-code">Carrier Code *</label>
                <input id="cm-code" className="form-input" value={carrierForm.carrierCode} onChange={(e) => setCarrierForm({ ...carrierForm, carrierCode: e.target.value })} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="cm-curr">Default Currency *</label>
                <input id="cm-curr" className="form-input" maxLength={3} value={carrierForm.defaultCurrencyCode} onChange={(e) => setCarrierForm({ ...carrierForm, defaultCurrencyCode: e.target.value.toUpperCase() })} required />
              </div>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="cm-name">Name *</label>
              <input id="cm-name" className="form-input" value={carrierForm.name} onChange={(e) => setCarrierForm({ ...carrierForm, name: e.target.value })} required />
            </div>
            <div className="billing-grid-3">
              <div className="form-field-group">
                <label className="field-label" htmlFor="cm-country">Country (Optional)</label>
                <input id="cm-country" className="form-input" maxLength={2} placeholder="US / NP" value={carrierForm.countryCode} onChange={(e) => setCarrierForm({ ...carrierForm, countryCode: e.target.value.toUpperCase() })} />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="cm-mode">Mode</label>
                <select id="cm-mode" className="form-select" value={carrierForm.mode} onChange={(e) => setCarrierForm({ ...carrierForm, mode: Number(e.target.value) })}>
                  {CARRIER_MODES.map((m) => <option key={m.value} value={m.value}>{m.label}</option>)}
                </select>
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="cm-integ">Integration Mode</label>
                <select id="cm-integ" className="form-select" value={carrierForm.integrationMode} onChange={(e) => setCarrierForm({ ...carrierForm, integrationMode: Number(e.target.value) })}>
                  {INTEGRATION_MODES.map((m) => <option key={m.value} value={m.value}>{m.label}</option>)}
                </select>
              </div>
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={() => setCarrierModalOpen(false)}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>Create Carrier</button>
            </div>
          </form>
        </Modal>

        {/* Add Service Modal */}
        <Modal isOpen={serviceModalOpen} onClose={() => setServiceModalOpen(false)} title={`Add Service — ${selectedCarrier?.carrierCode ?? ''}`}>
          <form onSubmit={async (e) => {
            e.preventDefault();
            if (!selectedCarrier) return;
            setBusy(true);
            setError(null);
            try {
              await carriersApi.addService(selectedCarrier.id, {
                serviceCode: serviceForm.serviceCode.trim(),
                serviceName: serviceForm.serviceName.trim(),
                serviceLevel: Number(serviceForm.serviceLevel),
                transitDaysMin: Number(serviceForm.transitDaysMin),
                transitDaysMax: Number(serviceForm.transitDaysMax),
                isGuaranteed: serviceForm.isGuaranteed,
              });
              setServiceModalOpen(false);
              setServiceForm({ serviceCode: '', serviceName: '', serviceLevel: 1, transitDaysMin: '1', transitDaysMax: '3', isGuaranteed: false });
              setSuccess('Carrier service added.');
              await loadAll();
            } catch (err) { setError(formatBillingApiError(err)); } finally { setBusy(false); }
          }} className="outbound-form-stack">
            <div className="billing-grid-2">
              <div className="form-field-group">
                <label className="field-label" htmlFor="svc-code">Service Code *</label>
                <input id="svc-code" className="form-input" value={serviceForm.serviceCode} onChange={(e) => setServiceForm({ ...serviceForm, serviceCode: e.target.value })} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="svc-level">Service Level</label>
                <select id="svc-level" className="form-select" value={serviceForm.serviceLevel} onChange={(e) => setServiceForm({ ...serviceForm, serviceLevel: Number(e.target.value) })}>
                  {SERVICE_LEVELS.map((s) => <option key={s.value} value={s.value}>{s.label}</option>)}
                </select>
              </div>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="svc-name">Service Name *</label>
              <input id="svc-name" className="form-input" value={serviceForm.serviceName} onChange={(e) => setServiceForm({ ...serviceForm, serviceName: e.target.value })} required />
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={() => setServiceModalOpen(false)}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>Add Service</button>
            </div>
          </form>
        </Modal>

        {/* Create Zone Modal */}
        <Modal isOpen={zoneModalOpen} onClose={() => setZoneModalOpen(false)} title="Create Shipping Zone">
          <form onSubmit={(e) => void handleCreateZone(e)} className="outbound-form-stack">
            <div className="billing-grid-2">
              <div className="form-field-group">
                <label className="field-label" htmlFor="zn-code">Zone Code *</label>
                <input id="zn-code" className="form-input" value={zoneForm.zoneCode} onChange={(e) => setZoneForm({ ...zoneForm, zoneCode: e.target.value })} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="zn-country">Country *</label>
                <input id="zn-country" className="form-input" maxLength={2} value={zoneForm.countryCode} onChange={(e) => setZoneForm({ ...zoneForm, countryCode: e.target.value.toUpperCase() })} required />
              </div>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="zn-name">Zone Name *</label>
              <input id="zn-name" className="form-input" value={zoneForm.name} onChange={(e) => setZoneForm({ ...zoneForm, name: e.target.value })} required />
            </div>
            <div className="billing-grid-2">
              <div className="form-field-group">
                <label className="field-label" htmlFor="zn-type">Zone Type</label>
                <select id="zn-type" className="form-select" value={zoneForm.zoneType} onChange={(e) => setZoneForm({ ...zoneForm, zoneType: Number(e.target.value) })}>
                  {ZONE_TYPES.map((t) => <option key={t.value} value={t.value}>{t.label}</option>)}
                </select>
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="zn-days">Default Transit Days</label>
                <input id="zn-days" type="number" min="0" className="form-input" value={zoneForm.defaultTransitDays} onChange={(e) => setZoneForm({ ...zoneForm, defaultTransitDays: e.target.value })} />
              </div>
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={() => setZoneModalOpen(false)}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>Create Zone</button>
            </div>
          </form>
        </Modal>

        {/* Add Zone Rule Modal */}
        <Modal isOpen={ruleModalOpen} onClose={() => setRuleModalOpen(false)} title={`Add Zone Rule — ${selectedZone?.zoneCode ?? ''}`}>
          <form onSubmit={async (e) => {
            e.preventDefault();
            if (!selectedZone) return;
            setBusy(true);
            setError(null);
            try {
              await shippingZonesApi.addRule(selectedZone.id, {
                destinationCountryCode: ruleForm.destinationCountryCode.trim().toUpperCase(),
                destinationStateOrProvince: ruleForm.destinationStateOrProvince.trim() || null,
                postalCodePrefix: ruleForm.postalCodePrefix.trim() || null,
                destinationCity: ruleForm.destinationCity.trim() || null,
                priority: Number(ruleForm.priority || 100),
              });
              setRuleModalOpen(false);
              setSuccess('Shipping zone rule added.');
              await loadAll();
            } catch (err) { setError(formatBillingApiError(err)); } finally { setBusy(false); }
          }} className="outbound-form-stack">
            <div className="billing-grid-2">
              <div className="form-field-group">
                <label className="field-label" htmlFor="zr-country">Destination Country *</label>
                <input id="zr-country" className="form-input" maxLength={2} value={ruleForm.destinationCountryCode} onChange={(e) => setRuleForm({ ...ruleForm, destinationCountryCode: e.target.value.toUpperCase() })} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="zr-postal">Postal Prefix</label>
                <input id="zr-postal" className="form-input" value={ruleForm.postalCodePrefix} onChange={(e) => setRuleForm({ ...ruleForm, postalCodePrefix: e.target.value })} />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="zr-state">State / Province</label>
                <input id="zr-state" className="form-input" value={ruleForm.destinationStateOrProvince} onChange={(e) => setRuleForm({ ...ruleForm, destinationStateOrProvince: e.target.value })} />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="zr-city">City</label>
                <input id="zr-city" className="form-input" value={ruleForm.destinationCity} onChange={(e) => setRuleForm({ ...ruleForm, destinationCity: e.target.value })} />
              </div>
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={() => setRuleModalOpen(false)}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>Add Rule</button>
            </div>
          </form>
        </Modal>

        {/* Create Rate Agreement Modal */}
        <Modal isOpen={agreeModalOpen} onClose={() => setAgreeModalOpen(false)} title="Create Carrier Rate Agreement">
          <form onSubmit={(e) => void handleCreateAgreement(e)} className="outbound-form-stack">
            <div className="billing-grid-2">
              <div className="form-field-group">
                <label className="field-label" htmlFor="ag-carrier">Carrier *</label>
                <select id="ag-carrier" className="form-select" value={agreeForm.carrierMasterId} onChange={(e) => {
                  const nextCarrierId = e.target.value;
                  const c = carriers.find((x) => x.id === nextCarrierId);
                  setAgreeForm((prev) => ({
                    ...prev,
                    carrierMasterId: nextCarrierId,
                    carrierCode: c?.carrierCode || '',
                    currency: c?.defaultCurrencyCode || prev.currency,
                  }));
                }}>
                  {carriers.map((c) => <option key={c.id} value={c.id}>{c.carrierCode} — {c.name}</option>)}
                </select>
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="ag-code">Agreement Code *</label>
                <input id="ag-code" className="form-input" value={agreeForm.agreementCode} onChange={(e) => { const v = e.target.value; setAgreeForm((prev) => ({ ...prev, agreementCode: v })); }} required />
              </div>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="ag-name">Name *</label>
              <input id="ag-name" className="form-input" value={agreeForm.name} onChange={(e) => { const v = e.target.value; setAgreeForm((prev) => ({ ...prev, name: v })); }} required />
            </div>
            <div className="billing-grid-3">
              <div className="form-field-group">
                <label className="field-label" htmlFor="ag-rate">Base Rate *</label>
                <input id="ag-rate" type="number" step="0.01" min="0" className="form-input" value={agreeForm.baseRate} onChange={(e) => { const v = e.target.value; setAgreeForm((prev) => ({ ...prev, baseRate: v })); }} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="ag-curr">Currency *</label>
                <input id="ag-curr" className="form-input" maxLength={3} value={agreeForm.currency} onChange={(e) => { const v = e.target.value.toUpperCase(); setAgreeForm((prev) => ({ ...prev, currency: v })); }} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="ag-uom">UOM</label>
                <select id="ag-uom" className="form-select" value={agreeForm.unitOfMeasure} onChange={(e) => { const v = e.target.value; setAgreeForm((prev) => ({ ...prev, unitOfMeasure: v })); }}>
                  <option value="KG">KG</option>
                  <option value="LB">LB</option>
                  <option value="UNIT">UNIT</option>
                  <option value="PIECE">PIECE</option>
                  <option value="SHIPMENT">SHIPMENT</option>
                </select>
              </div>
            </div>
            <div className="billing-grid-2">
              <div className="form-field-group">
                <label className="field-label" htmlFor="ag-service-level">Service Level (Optional)</label>
                <select
                  id="ag-service-level"
                  className="form-select"
                  value={agreeForm.carrierServiceLevel}
                  onChange={(e) => setAgreeForm({ ...agreeForm, carrierServiceLevel: e.target.value })}
                >
                  <option value="">All Service Levels</option>
                  {SERVICE_LEVELS.map((sl) => {
                    const selectedAgreeCarrier = carriers.find((c) => c.id === agreeForm.carrierMasterId);
                    const isConfigured = (selectedAgreeCarrier?.services ?? []).some(
                      (svc) => normalizeEnumLabel(svc.serviceLevel) === sl.label || String(svc.serviceLevel) === String(sl.value),
                    );
                    return (
                      <option key={sl.value} value={String(sl.value)}>
                        {sl.label}{isConfigured ? ' (Configured)' : ''}
                      </option>
                    );
                  })}
                </select>
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="ag-zone">Shipping Zone (Optional)</label>
                <select id="ag-zone" className="form-select" value={agreeForm.shippingZoneId} onChange={(e) => setAgreeForm({ ...agreeForm, shippingZoneId: e.target.value })}>
                  <option value="">All Zones</option>
                  {zones.map((z) => <option key={z.id} value={z.id}>{z.zoneCode} — {z.name}</option>)}
                </select>
              </div>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="ag-min">Minimum Charge</label>
              <input id="ag-min" type="number" step="0.01" min="0" className="form-input" value={agreeForm.minimumCharge} onChange={(e) => setAgreeForm({ ...agreeForm, minimumCharge: e.target.value })} />
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={() => setAgreeModalOpen(false)}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>Create Agreement</button>
            </div>
          </form>
        </Modal>
      </div>
    </PermissionGuard>
  );
};
