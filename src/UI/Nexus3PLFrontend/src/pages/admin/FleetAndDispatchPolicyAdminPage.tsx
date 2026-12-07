import React, { useCallback, useEffect, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { useOptionalFacility } from '../../context/FacilityContext';
import { PermissionGuard } from '../../components/auth/PermissionGuard';
import { dispatchPoliciesApi, fleetApi } from '../../services/fleetApi';
import { DispatchPolicyDto, DriverProfileDto, VehicleFleetDto } from '../../types/fleet';
import { formatBillingApiError, formatUtcDate, normalizeEnumLabel } from '../../utils/billingFormatters';
import { BillingAlert, BillingStatusBadge } from '../../components/billing/BillingShared';
import { Modal } from '../../components/common/Modal';
import '../../styles/billing.css';

type FleetTab = 'drivers' | 'vehicles' | 'policies';

const VEHICLE_TYPES = [
  { value: 1, label: 'Van' },
  { value: 2, label: 'BoxTruck' },
  { value: 3, label: 'SemiTrailer' },
  { value: 4, label: 'Motorcycle' },
  { value: 5, label: 'Pickup' },
  { value: 6, label: 'RefrigeratedTruck' },
];

export const FleetAndDispatchPolicyAdminPage: React.FC = () => {
  const { user, hasPermission, isSuperAdmin } = useAuth();
  const facilityCtx = useOptionalFacility();
  const activeFacility = facilityCtx?.activeFacility ?? null;

  const isStaff = user?.userType === 'Staff' || String(user?.userType) === '1';
  const canMutate = isStaff && (isSuperAdmin || hasPermission('dispatch:manage-runs') || hasPermission('global:compliance:manage'));

  const [activeTab, setActiveTab] = useState<FleetTab>('drivers');
  const [drivers, setDrivers] = useState<DriverProfileDto[]>([]);
  const [vehicles, setVehicles] = useState<VehicleFleetDto[]>([]);
  const [policies, setPolicies] = useState<DispatchPolicyDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);

  // Modals
  const [driverModalOpen, setDriverModalOpen] = useState(false);
  const [driverForm, setDriverForm] = useState({
    driverCode: '',
    fullName: '',
    licenseNumber: '',
    licenseCountryCode: 'US',
    licenseExpiryUtc: new Date(Date.now() + 365 * 86400_000).toISOString().slice(0, 10),
    phoneNumber: '',
  });

  const [vehicleModalOpen, setVehicleModalOpen] = useState(false);
  const [vehicleForm, setVehicleForm] = useState({
    vehicleCode: '',
    registrationNumber: '',
    vehicleType: 1,
    makeModel: '',
    maxWeightCapacityKg: '1500',
    maxVolumeCapacityCm3: '8000000',
    maxPackageCount: '200',
  });

  const [policyModalOpen, setPolicyModalOpen] = useState(false);
  const [policyForm, setPolicyForm] = useState({
    policyCode: '',
    name: '',
    countryCode: activeFacility?.countryCode || 'US',
    requireDriverProfile: true,
    requireVehicleAssignment: true,
    enforceVehicleCapacity: true,
    requireBillOfLadingBeforeDispatch: true,
    requireCustodyAcknowledgment: false,
    enableConditionalVcts: false,
    blockDispatchOnMissingVctsData: false,
  });

  const loadAll = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const [dList, vList, pList] = await Promise.all([
        fleetApi.listDrivers({ facilityId: activeFacility?.id ?? null }),
        fleetApi.listVehicles({ facilityId: activeFacility?.id ?? null }),
        dispatchPoliciesApi.list({ facilityId: activeFacility?.id ?? null }),
      ]);
      setDrivers(dList);
      setVehicles(vList);
      setPolicies(pList);
    } catch (err) {
      setError(formatBillingApiError(err));
    } finally {
      setLoading(false);
    }
  }, [activeFacility?.id]);

  useEffect(() => {
    if (isStaff) void loadAll();
  }, [isStaff, loadAll]);

  const handleCreateDriver = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const created = await fleetApi.createDriver({
        driverCode: driverForm.driverCode.trim(),
        fullName: driverForm.fullName.trim(),
        licenseNumber: driverForm.licenseNumber.trim(),
        licenseCountryCode: driverForm.licenseCountryCode.trim().toUpperCase() || null,
        licenseExpiryUtc: `${driverForm.licenseExpiryUtc}T23:59:59Z`,
        phoneNumber: driverForm.phoneNumber.trim() || null,
        facilityId: activeFacility?.id ?? null,
      });
      setDriverModalOpen(false);
      setSuccess(`Driver ${created.driverCode} created in Draft.`);
      await loadAll();
    } catch (err) {
      setError(formatBillingApiError(err));
    } finally {
      setBusy(false);
    }
  };

  const handleCreateVehicle = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const created = await fleetApi.createVehicle({
        vehicleCode: vehicleForm.vehicleCode.trim(),
        registrationNumber: vehicleForm.registrationNumber.trim(),
        vehicleType: Number(vehicleForm.vehicleType),
        makeModel: vehicleForm.makeModel.trim() || null,
        maxWeightCapacityKg: Number(vehicleForm.maxWeightCapacityKg),
        maxVolumeCapacityCm3: Number(vehicleForm.maxVolumeCapacityCm3),
        maxPackageCount: vehicleForm.maxPackageCount ? Number(vehicleForm.maxPackageCount) : null,
        facilityId: activeFacility?.id ?? null,
      });
      setVehicleModalOpen(false);
      setSuccess(`Vehicle ${created.vehicleCode} created in Draft.`);
      await loadAll();
    } catch (err) {
      setError(formatBillingApiError(err));
    } finally {
      setBusy(false);
    }
  };

  const handleCreatePolicy = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const created = await dispatchPoliciesApi.create({
        policyCode: policyForm.policyCode.trim(),
        name: policyForm.name.trim(),
        countryCode: policyForm.countryCode.trim().toUpperCase() || null,
        facilityId: activeFacility?.id ?? null,
        requireDriverProfile: policyForm.requireDriverProfile,
        requireVehicleAssignment: policyForm.requireVehicleAssignment,
        enforceVehicleCapacity: policyForm.enforceVehicleCapacity,
        requireBillOfLadingBeforeDispatch: policyForm.requireBillOfLadingBeforeDispatch,
        requireCustodyAcknowledgment: policyForm.requireCustodyAcknowledgment,
        enableConditionalVcts: policyForm.enableConditionalVcts,
        blockDispatchOnMissingVctsData: policyForm.blockDispatchOnMissingVctsData,
      });
      setPolicyModalOpen(false);
      setSuccess(`Dispatch policy ${created.policyCode} created in Draft.`);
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
        <p>Fleet, Driver & Dispatch Policy administration is restricted to authorized Staff.</p>
      </div>
    );
  }

  return (
    <PermissionGuard requiredPermissions={['dispatch:view', 'dispatch:manage-runs', 'billing:view']}>
      <div className="billing-workbench" data-testid="fleet-policy-admin">
        <div className="billing-card">
          <div className="billing-card-header">
            <div>
              <h2 className="billing-card-title">Fleet, Driver &amp; Dispatch Policy Masters (MDM-4.2)</h2>
              <p className="billing-card-subtitle">
                Manage DriverProfile eligibility, VehicleFleet capacity &amp; lifecycle, DispatchPolicy rules, and conditional Nepal VCTS pre-connector readiness.
              </p>
            </div>
            <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => void loadAll()} disabled={loading}>
              Refresh
            </button>
          </div>
        </div>

        <BillingAlert tone="error" message={error} onDismiss={() => setError(null)} />
        <BillingAlert tone="success" message={success} onDismiss={() => setSuccess(null)} />

        <div className="billing-tabs" role="tablist" aria-label="Fleet and dispatch policy sections">
          <button type="button" role="tab" aria-selected={activeTab === 'drivers'} className={`billing-tab ${activeTab === 'drivers' ? 'active' : ''}`} onClick={() => setActiveTab('drivers')}>
            Driver Profiles ({drivers.length})
          </button>
          <button type="button" role="tab" aria-selected={activeTab === 'vehicles'} className={`billing-tab ${activeTab === 'vehicles' ? 'active' : ''}`} onClick={() => setActiveTab('vehicles')}>
            Vehicle Fleet ({vehicles.length})
          </button>
          <button type="button" role="tab" aria-selected={activeTab === 'policies'} className={`billing-tab ${activeTab === 'policies' ? 'active' : ''}`} onClick={() => setActiveTab('policies')}>
            Dispatch Policies &amp; VCTS ({policies.length})
          </button>
        </div>

        {activeTab === 'drivers' && (
          <div className="billing-card">
            <div className="billing-card-header">
              <h3 className="billing-card-title">Driver Profiles</h3>
              {canMutate && (
                <button type="button" className="btn btn-primary billing-btn-sm" onClick={() => setDriverModalOpen(true)}>
                  New Driver
                </button>
              )}
            </div>
            {drivers.length === 0 ? (
              <div className="billing-empty">{loading ? 'Loading drivers...' : 'No driver profiles found.'}</div>
            ) : (
              <div className="billing-table-wrap">
                <table className="billing-table">
                  <thead>
                    <tr>
                      <th>Code</th>
                      <th>Name</th>
                      <th>License #</th>
                      <th>Expiry</th>
                      <th>Status</th>
                      <th>Actions</th>
                    </tr>
                  </thead>
                  <tbody>
                    {drivers.map((d) => {
                      const st = normalizeEnumLabel(d.status);
                      return (
                        <tr key={d.id}>
                          <td><code>{d.driverCode}</code></td>
                          <td>{d.fullName}</td>
                          <td><code>{d.licenseNumber}</code> ({d.licenseCountryCode || '—'})</td>
                          <td>{formatUtcDate(d.licenseExpiryUtc)}</td>
                          <td><BillingStatusBadge status={st} /></td>
                          <td>
                            {canMutate && st !== 'Active' && st !== 'Retired' && (
                              <button type="button" className="btn btn-primary billing-btn-sm" disabled={busy} onClick={async () => {
                                setBusy(true);
                                try {
                                  await fleetApi.activateDriver(d.id);
                                  setSuccess(`Driver ${d.driverCode} activated.`);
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
                                  await fleetApi.suspendDriver(d.id, 'Suspended via admin');
                                  setSuccess(`Driver ${d.driverCode} suspended.`);
                                  await loadAll();
                                } catch (err) { setError(formatBillingApiError(err)); } finally { setBusy(false); }
                              }}>
                                Suspend
                              </button>
                            )}
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        )}

        {activeTab === 'vehicles' && (
          <div className="billing-card">
            <div className="billing-card-header">
              <h3 className="billing-card-title">Vehicle Fleet</h3>
              {canMutate && (
                <button type="button" className="btn btn-primary billing-btn-sm" onClick={() => setVehicleModalOpen(true)}>
                  New Vehicle
                </button>
              )}
            </div>
            {vehicles.length === 0 ? (
              <div className="billing-empty">{loading ? 'Loading vehicles...' : 'No vehicles found.'}</div>
            ) : (
              <div className="billing-table-wrap">
                <table className="billing-table">
                  <thead>
                    <tr>
                      <th>Code</th>
                      <th>Registration</th>
                      <th>Type</th>
                      <th>Max Weight / Vol</th>
                      <th>Status</th>
                      <th>Actions</th>
                    </tr>
                  </thead>
                  <tbody>
                    {vehicles.map((v) => {
                      const st = normalizeEnumLabel(v.status);
                      return (
                        <tr key={v.id}>
                          <td><code>{v.vehicleCode}</code></td>
                          <td><code>{v.registrationNumber}</code></td>
                          <td>{normalizeEnumLabel(v.vehicleType)}</td>
                          <td>{v.maxWeightCapacityKg} kg / {v.maxPackageCount ?? '—'} pkgs</td>
                          <td><BillingStatusBadge status={st} /></td>
                          <td>
                            {canMutate && st !== 'Active' && st !== 'Retired' && (
                              <button type="button" className="btn btn-primary billing-btn-sm" disabled={busy} onClick={async () => {
                                setBusy(true);
                                try {
                                  await fleetApi.activateVehicle(v.id);
                                  setSuccess(`Vehicle ${v.vehicleCode} activated.`);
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
                                  await fleetApi.setVehicleMaintenance(v.id, 'Scheduled maintenance');
                                  setSuccess(`Vehicle ${v.vehicleCode} placed in maintenance.`);
                                  await loadAll();
                                } catch (err) { setError(formatBillingApiError(err)); } finally { setBusy(false); }
                              }}>
                                Maintenance
                              </button>
                            )}
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        )}

        {activeTab === 'policies' && (
          <div className="billing-card">
            <div className="billing-card-header">
              <h3 className="billing-card-title">Dispatch Policies &amp; Conditional VCTS</h3>
              {canMutate && (
                <button type="button" className="btn btn-primary billing-btn-sm" onClick={() => setPolicyModalOpen(true)}>
                  New Dispatch Policy
                </button>
              )}
            </div>
            {policies.length === 0 ? (
              <div className="billing-empty">{loading ? 'Loading dispatch policies...' : 'No dispatch policies found.'}</div>
            ) : (
              <div className="billing-table-wrap">
                <table className="billing-table">
                  <thead>
                    <tr>
                      <th>Code</th>
                      <th>Name</th>
                      <th>Country</th>
                      <th>Driver / Vehicle / Cap</th>
                      <th>Conditional VCTS</th>
                      <th>Status</th>
                      <th>Actions</th>
                    </tr>
                  </thead>
                  <tbody>
                    {policies.map((p) => {
                      const st = normalizeEnumLabel(p.status);
                      return (
                        <tr key={p.id}>
                          <td><code>{p.policyCode}</code></td>
                          <td>{p.name}</td>
                          <td>{p.countryCode || 'Global'}</td>
                          <td>
                            {p.requireDriverProfile ? 'Driver' : '—'} / {p.requireVehicleAssignment ? 'Vehicle' : '—'} / {p.enforceVehicleCapacity ? 'Cap' : '—'}
                          </td>
                          <td>{p.enableConditionalVcts ? (p.blockDispatchOnMissingVctsData ? 'Required (Pre-Connector)' : 'Advisory') : 'Off'}</td>
                          <td><BillingStatusBadge status={st} /></td>
                          <td>
                            {canMutate && st === 'Draft' && (
                              <button type="button" className="btn btn-primary billing-btn-sm" disabled={busy} onClick={async () => {
                                setBusy(true);
                                try {
                                  await dispatchPoliciesApi.activate(p.id);
                                  setSuccess(`Dispatch policy ${p.policyCode} activated.`);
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
                                  await dispatchPoliciesApi.archive(p.id);
                                  setSuccess(`Dispatch policy ${p.policyCode} archived.`);
                                  await loadAll();
                                } catch (err) { setError(formatBillingApiError(err)); } finally { setBusy(false); }
                              }}>
                                Archive
                              </button>
                            )}
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        )}

        <Modal isOpen={driverModalOpen} onClose={() => setDriverModalOpen(false)} title="Create Driver Profile">
          <form onSubmit={(e) => void handleCreateDriver(e)} className="outbound-form-stack">
            <div className="billing-grid-2">
              <div className="form-field-group">
                <label className="field-label" htmlFor="drv-code">Driver Code *</label>
                <input id="drv-code" className="form-input" value={driverForm.driverCode} onChange={(e) => { const v = e.target.value; setDriverForm((p) => ({ ...p, driverCode: v })); }} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="drv-name">Full Name *</label>
                <input id="drv-name" className="form-input" value={driverForm.fullName} onChange={(e) => { const v = e.target.value; setDriverForm((p) => ({ ...p, fullName: v })); }} required />
              </div>
            </div>
            <div className="billing-grid-3">
              <div className="form-field-group">
                <label className="field-label" htmlFor="drv-lic">License Number *</label>
                <input id="drv-lic" className="form-input" value={driverForm.licenseNumber} onChange={(e) => { const v = e.target.value; setDriverForm((p) => ({ ...p, licenseNumber: v })); }} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="drv-country">Country</label>
                <input id="drv-country" className="form-input" maxLength={2} value={driverForm.licenseCountryCode} onChange={(e) => { const v = e.target.value.toUpperCase(); setDriverForm((p) => ({ ...p, licenseCountryCode: v })); }} />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="drv-exp">License Expiry *</label>
                <input id="drv-exp" type="date" className="form-input" value={driverForm.licenseExpiryUtc} onChange={(e) => { const v = e.target.value; setDriverForm((p) => ({ ...p, licenseExpiryUtc: v })); }} required />
              </div>
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={() => setDriverModalOpen(false)}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>Create Driver</button>
            </div>
          </form>
        </Modal>

        <Modal isOpen={vehicleModalOpen} onClose={() => setVehicleModalOpen(false)} title="Create Vehicle Fleet">
          <form onSubmit={(e) => void handleCreateVehicle(e)} className="outbound-form-stack">
            <div className="billing-grid-3">
              <div className="form-field-group">
                <label className="field-label" htmlFor="veh-code">Vehicle Code *</label>
                <input id="veh-code" className="form-input" value={vehicleForm.vehicleCode} onChange={(e) => { const v = e.target.value; setVehicleForm((p) => ({ ...p, vehicleCode: v })); }} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="veh-reg">Registration # *</label>
                <input id="veh-reg" className="form-input" value={vehicleForm.registrationNumber} onChange={(e) => { const v = e.target.value; setVehicleForm((p) => ({ ...p, registrationNumber: v })); }} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="veh-type">Type</label>
                <select id="veh-type" className="form-select" value={vehicleForm.vehicleType} onChange={(e) => { const v = Number(e.target.value); setVehicleForm((p) => ({ ...p, vehicleType: v })); }}>
                  {VEHICLE_TYPES.map((t) => <option key={t.value} value={t.value}>{t.label}</option>)}
                </select>
              </div>
            </div>
            <div className="billing-grid-3">
              <div className="form-field-group">
                <label className="field-label" htmlFor="veh-weight">Max Weight (kg) *</label>
                <input id="veh-weight" type="number" step="0.1" min="1" className="form-input" value={vehicleForm.maxWeightCapacityKg} onChange={(e) => { const v = e.target.value; setVehicleForm((p) => ({ ...p, maxWeightCapacityKg: v })); }} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="veh-vol">Max Volume (cm3) *</label>
                <input id="veh-vol" type="number" step="1" min="1" className="form-input" value={vehicleForm.maxVolumeCapacityCm3} onChange={(e) => { const v = e.target.value; setVehicleForm((p) => ({ ...p, maxVolumeCapacityCm3: v })); }} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="veh-pkgs">Max Packages</label>
                <input id="veh-pkgs" type="number" min="1" className="form-input" value={vehicleForm.maxPackageCount} onChange={(e) => { const v = e.target.value; setVehicleForm((p) => ({ ...p, maxPackageCount: v })); }} />
              </div>
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={() => setVehicleModalOpen(false)}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>Create Vehicle</button>
            </div>
          </form>
        </Modal>

        <Modal isOpen={policyModalOpen} onClose={() => setPolicyModalOpen(false)} title="Create Dispatch Policy">
          <form onSubmit={(e) => void handleCreatePolicy(e)} className="outbound-form-stack">
            <div className="billing-grid-3">
              <div className="form-field-group">
                <label className="field-label" htmlFor="pol-code">Policy Code *</label>
                <input id="pol-code" className="form-input" value={policyForm.policyCode} onChange={(e) => { const v = e.target.value; setPolicyForm((p) => ({ ...p, policyCode: v })); }} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="pol-name">Name *</label>
                <input id="pol-name" className="form-input" value={policyForm.name} onChange={(e) => { const v = e.target.value; setPolicyForm((p) => ({ ...p, name: v })); }} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="pol-country">Country (Optional)</label>
                <input id="pol-country" className="form-input" maxLength={2} value={policyForm.countryCode} onChange={(e) => { const v = e.target.value.toUpperCase(); setPolicyForm((p) => ({ ...p, countryCode: v })); }} />
              </div>
            </div>
            <div className="billing-grid-2">
              <label><input type="checkbox" checked={policyForm.requireDriverProfile} onChange={(e) => setPolicyForm((p) => ({ ...p, requireDriverProfile: e.target.checked }))} /> Require Driver Profile</label>
              <label><input type="checkbox" checked={policyForm.requireVehicleAssignment} onChange={(e) => setPolicyForm((p) => ({ ...p, requireVehicleAssignment: e.target.checked }))} /> Require Vehicle Assignment</label>
              <label><input type="checkbox" checked={policyForm.enforceVehicleCapacity} onChange={(e) => setPolicyForm((p) => ({ ...p, enforceVehicleCapacity: e.target.checked }))} /> Enforce Vehicle Capacity</label>
              <label><input type="checkbox" checked={policyForm.enableConditionalVcts} onChange={(e) => setPolicyForm((p) => ({ ...p, enableConditionalVcts: e.target.checked }))} /> Enable Conditional Nepal VCTS Readiness</label>
              <label><input type="checkbox" checked={policyForm.blockDispatchOnMissingVctsData} onChange={(e) => setPolicyForm((p) => ({ ...p, blockDispatchOnMissingVctsData: e.target.checked }))} /> Block Dispatch on Missing VCTS Data</label>
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={() => setPolicyModalOpen(false)}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>Create Policy</button>
            </div>
          </form>
        </Modal>
      </div>
    </PermissionGuard>
  );
};
