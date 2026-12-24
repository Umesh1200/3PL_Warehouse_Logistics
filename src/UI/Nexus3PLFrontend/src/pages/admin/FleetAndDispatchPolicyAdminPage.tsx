import React, { useCallback, useEffect, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { useOptionalFacility } from '../../context/FacilityContext';
import { PermissionGuard } from '../../components/auth/PermissionGuard';
import { adminApi } from '../../services/adminApi';
import { carriersApi } from '../../services/carriersApi';
import { dispatchPoliciesApi, fleetApi } from '../../services/fleetApi';
import { ClientDto, UserDto, UserType } from '../../types/auth';
import { CarrierMasterDto } from '../../types/carriers';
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

function toVehicleTypeNum(v: number | string): number {
  if (typeof v === 'number') return v;
  const found = VEHICLE_TYPES.find((t) => t.label.toLowerCase() === v.toLowerCase());
  return found ? found.value : 1;
}

export const FleetAndDispatchPolicyAdminPage: React.FC = () => {
  const { user, hasPermission, isSuperAdmin } = useAuth();
  const facilityCtx = useOptionalFacility();
  const activeFacility = facilityCtx?.activeFacility ?? null;
  const facilities = facilityCtx?.facilities ?? [];

  const isStaff = user?.userType === 'Staff' || String(user?.userType) === '1';
  const canMutate = isStaff && (isSuperAdmin || hasPermission('dispatch:manage-runs') || hasPermission('global:compliance:manage'));

  const [activeTab, setActiveTab] = useState<FleetTab>('drivers');
  const [drivers, setDrivers] = useState<DriverProfileDto[]>([]);
  const [vehicles, setVehicles] = useState<VehicleFleetDto[]>([]);
  const [policies, setPolicies] = useState<DispatchPolicyDto[]>([]);
  const [clients, setClients] = useState<ClientDto[]>([]);
  const [driverUsers, setDriverUsers] = useState<UserDto[]>([]);
  const [carriers, setCarriers] = useState<CarrierMasterDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);

  // Driver modal state (create & edit)
  const [driverModalOpen, setDriverModalOpen] = useState(false);
  const [editingDriverId, setEditingDriverId] = useState<string | null>(null);
  const [driverForm, setDriverForm] = useState({
    driverCode: '',
    fullName: '',
    licenseNumber: '',
    licenseCountryCode: 'US',
    licenseExpiryUtc: new Date(Date.now() + 365 * 86400_000).toISOString().slice(0, 10),
    phoneNumber: '',
    email: '',
    nationalIdNumber: '',
    userId: '',
    facilityId: activeFacility?.id ?? '',
    clientId: '',
    carrierMasterId: '',
    notes: '',
  });

  // Vehicle modal state (create & edit)
  const [vehicleModalOpen, setVehicleModalOpen] = useState(false);
  const [editingVehicleId, setEditingVehicleId] = useState<string | null>(null);
  const [vehicleForm, setVehicleForm] = useState({
    vehicleCode: '',
    registrationNumber: '',
    vehicleType: 1,
    makeModel: '',
    facilityId: activeFacility?.id ?? '',
    carrierMasterId: '',
    defaultDriverProfileId: '',
    maxWeightCapacityKg: '1500',
    maxVolumeCapacityCm3: '8000000',
    maxPackageCount: '200',
    registrationExpiryUtc: '',
    insuranceExpiryUtc: '',
    notes: '',
  });

  // Policy modal state (create & edit)
  const [policyModalOpen, setPolicyModalOpen] = useState(false);
  const [editingPolicyId, setEditingPolicyId] = useState<string | null>(null);
  const [policyForm, setPolicyForm] = useState({
    policyCode: '',
    name: '',
    countryCode: activeFacility?.countryCode || 'US',
    facilityId: activeFacility?.id ?? '',
    clientId: '',
    carrierMasterId: '',
    requireDriverProfile: true,
    requireVehicleAssignment: true,
    enforceVehicleCapacity: true,
    requireBillOfLadingBeforeDispatch: true,
    requireCustodyAcknowledgment: false,
    enableConditionalVcts: false,
    blockDispatchOnMissingVctsData: false,
    vctsConsignmentThresholdAmount: '',
    effectiveFromUtc: new Date().toISOString().slice(0, 10),
    effectiveToUtc: '',
    notes: '',
  });

  const closeDriverModal = useCallback(() => setDriverModalOpen(false), []);
  const closeVehicleModal = useCallback(() => setVehicleModalOpen(false), []);
  const closePolicyModal = useCallback(() => setPolicyModalOpen(false), []);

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

      const [cRes, uRes, carRes] = await Promise.allSettled([
        adminApi.getClients({ pageSize: 200 }),
        adminApi.getUsers({ pageSize: 200 }),
        carriersApi.list({ isActive: true }),
      ]);
      if (cRes.status === 'fulfilled') setClients(cRes.value.items ?? []);
      if (uRes.status === 'fulfilled') {
        const users = uRes.value.items ?? [];
        setDriverUsers(users.filter((u) => u.userType === UserType.Driver || String(u.userType) === 'Driver' || String(u.userType) === '3'));
      }
      if (carRes.status === 'fulfilled') setCarriers(carRes.value ?? []);
    } catch (err) {
      setError(formatBillingApiError(err));
    } finally {
      setLoading(false);
    }
  }, [activeFacility?.id]);

  useEffect(() => {
    if (isStaff) void loadAll();
  }, [isStaff, loadAll]);

  const openCreateDriver = () => {
    setEditingDriverId(null);
    setDriverForm({
      driverCode: '',
      fullName: '',
      licenseNumber: '',
      licenseCountryCode: activeFacility?.countryCode || 'US',
      licenseExpiryUtc: new Date(Date.now() + 365 * 86400_000).toISOString().slice(0, 10),
      phoneNumber: '',
      email: '',
      nationalIdNumber: '',
      userId: '',
      facilityId: activeFacility?.id ?? '',
      clientId: '',
      carrierMasterId: '',
      notes: '',
    });
    setDriverModalOpen(true);
  };

  const openEditDriver = (d: DriverProfileDto) => {
    setEditingDriverId(d.id);
    setDriverForm({
      driverCode: d.driverCode,
      fullName: d.fullName,
      licenseNumber: d.licenseNumber,
      licenseCountryCode: d.licenseCountryCode || 'US',
      licenseExpiryUtc: d.licenseExpiryUtc ? d.licenseExpiryUtc.slice(0, 10) : '',
      phoneNumber: d.phoneNumber || '',
      email: d.email || '',
      nationalIdNumber: '',
      userId: d.userId || '',
      facilityId: d.facilityId || '',
      clientId: d.clientId || '',
      carrierMasterId: d.carrierMasterId || '',
      notes: d.notes || '',
    });
    setDriverModalOpen(true);
  };

  const openCreateVehicle = () => {
    setEditingVehicleId(null);
    setVehicleForm({
      vehicleCode: '',
      registrationNumber: '',
      vehicleType: 1,
      makeModel: '',
      facilityId: activeFacility?.id ?? '',
      carrierMasterId: '',
      defaultDriverProfileId: '',
      maxWeightCapacityKg: '1500',
      maxVolumeCapacityCm3: '8000000',
      maxPackageCount: '200',
      registrationExpiryUtc: '',
      insuranceExpiryUtc: '',
      notes: '',
    });
    setVehicleModalOpen(true);
  };

  const openEditVehicle = (v: VehicleFleetDto) => {
    setEditingVehicleId(v.id);
    setVehicleForm({
      vehicleCode: v.vehicleCode,
      registrationNumber: v.registrationNumber,
      vehicleType: toVehicleTypeNum(v.vehicleType),
      makeModel: v.makeModel || '',
      facilityId: v.facilityId || '',
      carrierMasterId: v.carrierMasterId || '',
      defaultDriverProfileId: v.defaultDriverProfileId || '',
      maxWeightCapacityKg: String(v.maxWeightCapacityKg),
      maxVolumeCapacityCm3: String(v.maxVolumeCapacityCm3),
      maxPackageCount: v.maxPackageCount != null ? String(v.maxPackageCount) : '',
      registrationExpiryUtc: v.registrationExpiryUtc ? v.registrationExpiryUtc.slice(0, 10) : '',
      insuranceExpiryUtc: v.insuranceExpiryUtc ? v.insuranceExpiryUtc.slice(0, 10) : '',
      notes: v.notes || '',
    });
    setVehicleModalOpen(true);
  };

  const openCreatePolicy = () => {
    setEditingPolicyId(null);
    setPolicyForm({
      policyCode: '',
      name: '',
      countryCode: activeFacility?.countryCode || 'US',
      facilityId: activeFacility?.id ?? '',
      clientId: '',
      carrierMasterId: '',
      requireDriverProfile: true,
      requireVehicleAssignment: true,
      enforceVehicleCapacity: true,
      requireBillOfLadingBeforeDispatch: true,
      requireCustodyAcknowledgment: false,
      enableConditionalVcts: false,
      blockDispatchOnMissingVctsData: false,
      vctsConsignmentThresholdAmount: '',
      effectiveFromUtc: new Date().toISOString().slice(0, 10),
      effectiveToUtc: '',
      notes: '',
    });
    setPolicyModalOpen(true);
  };

  const openEditPolicy = (p: DispatchPolicyDto) => {
    setEditingPolicyId(p.id);
    setPolicyForm({
      policyCode: p.policyCode,
      name: p.name,
      countryCode: p.countryCode || '',
      facilityId: p.facilityId || '',
      clientId: p.clientId || '',
      carrierMasterId: p.carrierMasterId || '',
      requireDriverProfile: p.requireDriverProfile,
      requireVehicleAssignment: p.requireVehicleAssignment,
      enforceVehicleCapacity: p.enforceVehicleCapacity,
      requireBillOfLadingBeforeDispatch: p.requireBillOfLadingBeforeDispatch,
      requireCustodyAcknowledgment: p.requireCustodyAcknowledgment,
      enableConditionalVcts: p.enableConditionalVcts,
      blockDispatchOnMissingVctsData: p.blockDispatchOnMissingVctsData,
      vctsConsignmentThresholdAmount: p.vctsConsignmentThresholdAmount != null ? String(p.vctsConsignmentThresholdAmount) : '',
      effectiveFromUtc: p.effectiveFromUtc ? p.effectiveFromUtc.slice(0, 10) : new Date().toISOString().slice(0, 10),
      effectiveToUtc: p.effectiveToUtc ? p.effectiveToUtc.slice(0, 10) : '',
      notes: p.notes || '',
    });
    setPolicyModalOpen(true);
  };

  const handleSaveDriver = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const payload = {
        fullName: driverForm.fullName.trim(),
        licenseNumber: driverForm.licenseNumber.trim(),
        licenseCountryCode: driverForm.licenseCountryCode.trim().toUpperCase() || null,
        licenseExpiryUtc: `${driverForm.licenseExpiryUtc}T23:59:59Z`,
        phoneNumber: driverForm.phoneNumber.trim() || null,
        email: driverForm.email.trim() || null,
        nationalIdNumber: driverForm.nationalIdNumber.trim() || null,
        userId: driverForm.userId || null,
        facilityId: driverForm.facilityId || null,
        clientId: driverForm.clientId || null,
        carrierMasterId: driverForm.carrierMasterId || null,
        notes: driverForm.notes.trim() || null,
      };
      if (editingDriverId) {
        const updated = await fleetApi.updateDriver(editingDriverId, payload);
        setSuccess(`Driver ${updated.driverCode} updated.`);
      } else {
        const created = await fleetApi.createDriver({
          driverCode: driverForm.driverCode.trim(),
          ...payload,
        });
        setSuccess(`Driver ${created.driverCode} created in Draft.`);
      }
      setDriverModalOpen(false);
      await loadAll();
    } catch (err) {
      setError(formatBillingApiError(err));
    } finally {
      setBusy(false);
    }
  };

  const handleSaveVehicle = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const payload = {
        registrationNumber: vehicleForm.registrationNumber.trim(),
        vehicleType: Number(vehicleForm.vehicleType),
        makeModel: vehicleForm.makeModel.trim() || null,
        maxWeightCapacityKg: Number(vehicleForm.maxWeightCapacityKg),
        maxVolumeCapacityCm3: Number(vehicleForm.maxVolumeCapacityCm3),
        maxPackageCount: vehicleForm.maxPackageCount ? Number(vehicleForm.maxPackageCount) : null,
        facilityId: vehicleForm.facilityId || null,
        carrierMasterId: vehicleForm.carrierMasterId || null,
        defaultDriverProfileId: vehicleForm.defaultDriverProfileId || null,
        registrationExpiryUtc: vehicleForm.registrationExpiryUtc ? `${vehicleForm.registrationExpiryUtc}T23:59:59Z` : null,
        insuranceExpiryUtc: vehicleForm.insuranceExpiryUtc ? `${vehicleForm.insuranceExpiryUtc}T23:59:59Z` : null,
        notes: vehicleForm.notes.trim() || null,
      };
      if (editingVehicleId) {
        const updated = await fleetApi.updateVehicle(editingVehicleId, payload);
        setSuccess(`Vehicle ${updated.vehicleCode} updated.`);
      } else {
        const created = await fleetApi.createVehicle({
          vehicleCode: vehicleForm.vehicleCode.trim(),
          ...payload,
        });
        setSuccess(`Vehicle ${created.vehicleCode} created in Draft.`);
      }
      setVehicleModalOpen(false);
      await loadAll();
    } catch (err) {
      setError(formatBillingApiError(err));
    } finally {
      setBusy(false);
    }
  };

  const handleSavePolicy = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const effectiveFromIso = `${policyForm.effectiveFromUtc || new Date().toISOString().slice(0, 10)}T00:00:00Z`;
      const effectiveToIso = policyForm.effectiveToUtc ? `${policyForm.effectiveToUtc}T23:59:59Z` : null;
      const thresholdVal = policyForm.vctsConsignmentThresholdAmount ? Number(policyForm.vctsConsignmentThresholdAmount) : null;

      if (editingPolicyId) {
        const updated = await dispatchPoliciesApi.update(editingPolicyId, {
          name: policyForm.name.trim(),
          requireDriverProfile: policyForm.requireDriverProfile,
          requireVehicleAssignment: policyForm.requireVehicleAssignment,
          enforceVehicleCapacity: policyForm.enforceVehicleCapacity,
          requireBillOfLadingBeforeDispatch: policyForm.requireBillOfLadingBeforeDispatch,
          requireCustodyAcknowledgment: policyForm.requireCustodyAcknowledgment,
          enableConditionalVcts: policyForm.enableConditionalVcts,
          blockDispatchOnMissingVctsData: policyForm.blockDispatchOnMissingVctsData,
          vctsConsignmentThresholdAmount: thresholdVal,
          effectiveFromUtc: effectiveFromIso,
          effectiveToUtc: effectiveToIso,
          notes: policyForm.notes.trim() || null,
        });
        setSuccess(`Dispatch policy ${updated.policyCode} updated.`);
      } else {
        const created = await dispatchPoliciesApi.create({
          policyCode: policyForm.policyCode.trim(),
          name: policyForm.name.trim(),
          countryCode: policyForm.countryCode.trim().toUpperCase() || null,
          facilityId: policyForm.facilityId || null,
          clientId: policyForm.clientId || null,
          carrierMasterId: policyForm.carrierMasterId || null,
          requireDriverProfile: policyForm.requireDriverProfile,
          requireVehicleAssignment: policyForm.requireVehicleAssignment,
          enforceVehicleCapacity: policyForm.enforceVehicleCapacity,
          requireBillOfLadingBeforeDispatch: policyForm.requireBillOfLadingBeforeDispatch,
          requireCustodyAcknowledgment: policyForm.requireCustodyAcknowledgment,
          enableConditionalVcts: policyForm.enableConditionalVcts,
          blockDispatchOnMissingVctsData: policyForm.blockDispatchOnMissingVctsData,
          vctsConsignmentThresholdAmount: thresholdVal,
          effectiveFromUtc: effectiveFromIso,
          effectiveToUtc: effectiveToIso,
          notes: policyForm.notes.trim() || null,
        });
        setSuccess(`Dispatch policy ${created.policyCode} created in Draft.`);
      }
      setPolicyModalOpen(false);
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
        <p>Fleet, Driver &amp; Dispatch Policy administration is restricted to authorized Staff.</p>
      </div>
    );
  }

  const eligibleDefaultDrivers = drivers.filter((d) => d.isActive && !d.clientId);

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
          <button type="button" role="tab" aria-selected={activeTab === 'drivers'} className={`billing-tab-btn ${activeTab === 'drivers' ? 'active' : ''}`} onClick={() => setActiveTab('drivers')}>
            Driver Profiles ({drivers.length})
          </button>
          <button type="button" role="tab" aria-selected={activeTab === 'vehicles'} className={`billing-tab-btn ${activeTab === 'vehicles' ? 'active' : ''}`} onClick={() => setActiveTab('vehicles')}>
            Vehicle Fleet ({vehicles.length})
          </button>
          <button type="button" role="tab" aria-selected={activeTab === 'policies'} className={`billing-tab-btn ${activeTab === 'policies' ? 'active' : ''}`} onClick={() => setActiveTab('policies')}>
            Dispatch Policies &amp; VCTS ({policies.length})
          </button>
        </div>

        {activeTab === 'drivers' && (
          <div className="billing-card">
            <div className="billing-card-header">
              <h3 className="billing-card-title">Driver Profiles</h3>
              {canMutate && (
                <button type="button" className="btn btn-primary billing-btn-sm" onClick={openCreateDriver}>
                  New Driver
                </button>
              )}
            </div>
            {drivers.length === 0 ? (
              <div className="billing-empty">{loading ? 'Loading drivers...' : 'No driver profiles found.'}</div>
            ) : (
              <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Driver profiles table">
                <table className="billing-table">
                  <thead>
                    <tr>
                      <th>Code</th>
                      <th>Name</th>
                      <th>License #</th>
                      <th>Expiry</th>
                      <th>Scope / User</th>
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
                          <td>
                            {d.carrierMasterId ? carriers.find((c) => c.id === d.carrierMasterId)?.carrierCode || 'Carrier' : 'Any Carrier'}
                            {d.userId ? ' • User Bound' : ''}
                          </td>
                          <td><BillingStatusBadge status={st} /></td>
                          <td style={{ display: 'flex', gap: '0.35rem', flexWrap: 'wrap' }}>
                            {canMutate && st !== 'Retired' && (
                              <button type="button" className="btn btn-secondary billing-btn-sm" disabled={busy} onClick={() => openEditDriver(d)}>
                                Edit
                              </button>
                            )}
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
                            {canMutate && st !== 'Retired' && (
                              <button type="button" className="btn btn-secondary billing-btn-sm" disabled={busy} onClick={async () => {
                                setBusy(true);
                                try {
                                  await fleetApi.retireDriver(d.id, 'Retired via admin');
                                  setSuccess(`Driver ${d.driverCode} retired.`);
                                  await loadAll();
                                } catch (err) { setError(formatBillingApiError(err)); } finally { setBusy(false); }
                              }}>
                                Retire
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
                <button type="button" className="btn btn-primary billing-btn-sm" onClick={openCreateVehicle}>
                  New Vehicle
                </button>
              )}
            </div>
            {vehicles.length === 0 ? (
              <div className="billing-empty">{loading ? 'Loading vehicles...' : 'No vehicles found.'}</div>
            ) : (
              <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Vehicle fleet table">
                <table className="billing-table">
                  <thead>
                    <tr>
                      <th>Code</th>
                      <th>Registration</th>
                      <th>Type</th>
                      <th>Max Weight / Vol</th>
                      <th>Default Driver</th>
                      <th>Status</th>
                      <th>Actions</th>
                    </tr>
                  </thead>
                  <tbody>
                    {vehicles.map((v) => {
                      const st = normalizeEnumLabel(v.status);
                      const defDrv = v.defaultDriverProfileId ? drivers.find((d) => d.id === v.defaultDriverProfileId) : null;
                      return (
                        <tr key={v.id}>
                          <td><code>{v.vehicleCode}</code></td>
                          <td><code>{v.registrationNumber}</code></td>
                          <td>{normalizeEnumLabel(v.vehicleType)}</td>
                          <td>{v.maxWeightCapacityKg} kg / {v.maxPackageCount ?? '—'} pkgs</td>
                          <td>{defDrv ? `${defDrv.driverCode} (${defDrv.fullName})` : '—'}</td>
                          <td><BillingStatusBadge status={st} /></td>
                          <td style={{ display: 'flex', gap: '0.35rem', flexWrap: 'wrap' }}>
                            {canMutate && st !== 'Retired' && (
                              <button type="button" className="btn btn-secondary billing-btn-sm" disabled={busy} onClick={() => openEditVehicle(v)}>
                                Edit
                              </button>
                            )}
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
                              <>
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
                                <button type="button" className="btn btn-secondary billing-btn-sm" disabled={busy} onClick={async () => {
                                  setBusy(true);
                                  try {
                                    await fleetApi.suspendVehicle(v.id, 'Suspended via admin');
                                    setSuccess(`Vehicle ${v.vehicleCode} suspended.`);
                                    await loadAll();
                                  } catch (err) { setError(formatBillingApiError(err)); } finally { setBusy(false); }
                                }}>
                                  Suspend
                                </button>
                              </>
                            )}
                            {canMutate && st !== 'Retired' && (
                              <button type="button" className="btn btn-secondary billing-btn-sm" disabled={busy} onClick={async () => {
                                setBusy(true);
                                try {
                                  await fleetApi.retireVehicle(v.id, 'Retired via admin');
                                  setSuccess(`Vehicle ${v.vehicleCode} retired.`);
                                  await loadAll();
                                } catch (err) { setError(formatBillingApiError(err)); } finally { setBusy(false); }
                              }}>
                                Retire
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
                <button type="button" className="btn btn-primary billing-btn-sm" onClick={openCreatePolicy}>
                  New Dispatch Policy
                </button>
              )}
            </div>
            {policies.length === 0 ? (
              <div className="billing-empty">{loading ? 'Loading dispatch policies...' : 'No dispatch policies found.'}</div>
            ) : (
              <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Dispatch policies table">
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
                          <td style={{ display: 'flex', gap: '0.35rem', flexWrap: 'wrap' }}>
                            {canMutate && st !== 'Archived' && (
                              <button type="button" className="btn btn-secondary billing-btn-sm" disabled={busy} onClick={() => openEditPolicy(p)}>
                                Edit
                              </button>
                            )}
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

        <Modal isOpen={driverModalOpen} onClose={closeDriverModal} title={editingDriverId ? 'Edit Driver Profile' : 'Create Driver Profile'}>
          <form onSubmit={(e) => void handleSaveDriver(e)} className="outbound-form-stack">
            <div className="billing-grid-2">
              <div className="form-field-group">
                <label className="field-label" htmlFor="drv-code">Driver Code *</label>
                <input id="drv-code" className="form-input" value={driverForm.driverCode} disabled={Boolean(editingDriverId)} onChange={(e) => { const v = e.target.value; setDriverForm((p) => ({ ...p, driverCode: v })); }} required />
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
            <div className="billing-grid-3">
              <div className="form-field-group">
                <label className="field-label" htmlFor="drv-phone">Phone Number</label>
                <input id="drv-phone" className="form-input" value={driverForm.phoneNumber} onChange={(e) => { const v = e.target.value; setDriverForm((p) => ({ ...p, phoneNumber: v })); }} />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="drv-email">Email</label>
                <input id="drv-email" type="email" className="form-input" value={driverForm.email} onChange={(e) => { const v = e.target.value; setDriverForm((p) => ({ ...p, email: v })); }} />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="drv-nid">National ID (Optional)</label>
                <input id="drv-nid" className="form-input" value={driverForm.nationalIdNumber} onChange={(e) => { const v = e.target.value; setDriverForm((p) => ({ ...p, nationalIdNumber: v })); }} />
              </div>
            </div>
            <div className="billing-grid-2">
              <div className="form-field-group">
                <label className="field-label" htmlFor="drv-facility">Facility Scope</label>
                <select id="drv-facility" className="form-select" value={driverForm.facilityId} onChange={(e) => { const v = e.target.value; setDriverForm((p) => ({ ...p, facilityId: v })); }}>
                  {isSuperAdmin && <option value="">Global (All Facilities)</option>}
                  {facilities.map((f) => <option key={f.id} value={f.id}>{f.facilityCode} — {f.name}</option>)}
                </select>
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="drv-client">Client Scope (Optional)</label>
                <select id="drv-client" className="form-select" value={driverForm.clientId} onChange={(e) => { const v = e.target.value; setDriverForm((p) => ({ ...p, clientId: v })); }}>
                  <option value="">All Clients in Facility</option>
                  {clients.map((c) => <option key={c.id} value={c.id}>{c.accountCode} — {c.companyName}</option>)}
                </select>
              </div>
            </div>
            <div className="billing-grid-2">
              <div className="form-field-group">
                <label className="field-label" htmlFor="drv-carrier">Carrier Association (Optional)</label>
                <select id="drv-carrier" className="form-select" value={driverForm.carrierMasterId} onChange={(e) => { const v = e.target.value; setDriverForm((p) => ({ ...p, carrierMasterId: v })); }}>
                  <option value="">Any Carrier</option>
                  {carriers.map((c) => <option key={c.id} value={c.id}>{c.carrierCode} — {c.name}</option>)}
                </select>
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="drv-user">Linked Driver User (Optional)</label>
                <select id="drv-user" className="form-select" value={driverForm.userId} onChange={(e) => { const v = e.target.value; setDriverForm((p) => ({ ...p, userId: v })); }}>
                  <option value="">External / Unlinked Driver</option>
                  {driverUsers.map((u) => <option key={u.id} value={u.id}>{u.email} ({u.firstName} {u.lastName})</option>)}
                </select>
              </div>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="drv-notes">Notes</label>
              <input id="drv-notes" className="form-input" value={driverForm.notes} onChange={(e) => { const v = e.target.value; setDriverForm((p) => ({ ...p, notes: v })); }} />
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={closeDriverModal}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>{editingDriverId ? 'Save Driver' : 'Create Driver'}</button>
            </div>
          </form>
        </Modal>

        <Modal isOpen={vehicleModalOpen} onClose={closeVehicleModal} title={editingVehicleId ? 'Edit Vehicle Fleet' : 'Create Vehicle Fleet'}>
          <form onSubmit={(e) => void handleSaveVehicle(e)} className="outbound-form-stack">
            <div className="billing-grid-3">
              <div className="form-field-group">
                <label className="field-label" htmlFor="veh-code">Vehicle Code *</label>
                <input id="veh-code" className="form-input" value={vehicleForm.vehicleCode} disabled={Boolean(editingVehicleId)} onChange={(e) => { const v = e.target.value; setVehicleForm((p) => ({ ...p, vehicleCode: v })); }} required />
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
            <div className="billing-grid-3">
              <div className="form-field-group">
                <label className="field-label" htmlFor="veh-make">Make / Model</label>
                <input id="veh-make" className="form-input" value={vehicleForm.makeModel} onChange={(e) => { const v = e.target.value; setVehicleForm((p) => ({ ...p, makeModel: v })); }} />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="veh-reg-exp">Reg. Expiry</label>
                <input id="veh-reg-exp" type="date" className="form-input" value={vehicleForm.registrationExpiryUtc} onChange={(e) => { const v = e.target.value; setVehicleForm((p) => ({ ...p, registrationExpiryUtc: v })); }} />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="veh-ins-exp">Insurance Expiry</label>
                <input id="veh-ins-exp" type="date" className="form-input" value={vehicleForm.insuranceExpiryUtc} onChange={(e) => { const v = e.target.value; setVehicleForm((p) => ({ ...p, insuranceExpiryUtc: v })); }} />
              </div>
            </div>
            <div className="billing-grid-3">
              <div className="form-field-group">
                <label className="field-label" htmlFor="veh-facility">Facility Scope</label>
                <select id="veh-facility" className="form-select" value={vehicleForm.facilityId} onChange={(e) => { const v = e.target.value; setVehicleForm((p) => ({ ...p, facilityId: v })); }}>
                  {isSuperAdmin && <option value="">Global (All Facilities)</option>}
                  {facilities.map((f) => <option key={f.id} value={f.id}>{f.facilityCode} — {f.name}</option>)}
                </select>
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="veh-carrier">Carrier Association</label>
                <select id="veh-carrier" className="form-select" value={vehicleForm.carrierMasterId} onChange={(e) => { const v = e.target.value; setVehicleForm((p) => ({ ...p, carrierMasterId: v })); }}>
                  <option value="">Any Carrier</option>
                  {carriers.map((c) => <option key={c.id} value={c.id}>{c.carrierCode} — {c.name}</option>)}
                </select>
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="veh-def-drv">Default Driver (Optional)</label>
                <select id="veh-def-drv" className="form-select" value={vehicleForm.defaultDriverProfileId} onChange={(e) => { const v = e.target.value; setVehicleForm((p) => ({ ...p, defaultDriverProfileId: v })); }}>
                  <option value="">None</option>
                  {eligibleDefaultDrivers.map((d) => <option key={d.id} value={d.id}>{d.driverCode} — {d.fullName}</option>)}
                </select>
              </div>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="veh-notes">Notes</label>
              <input id="veh-notes" className="form-input" value={vehicleForm.notes} onChange={(e) => { const v = e.target.value; setVehicleForm((p) => ({ ...p, notes: v })); }} />
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={closeVehicleModal}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>{editingVehicleId ? 'Save Vehicle' : 'Create Vehicle'}</button>
            </div>
          </form>
        </Modal>

        <Modal isOpen={policyModalOpen} onClose={closePolicyModal} title={editingPolicyId ? 'Edit Dispatch Policy' : 'Create Dispatch Policy'}>
          <form onSubmit={(e) => void handleSavePolicy(e)} className="outbound-form-stack">
            <div className="billing-grid-3">
              <div className="form-field-group">
                <label className="field-label" htmlFor="pol-code">Policy Code *</label>
                <input id="pol-code" className="form-input" value={policyForm.policyCode} disabled={Boolean(editingPolicyId)} onChange={(e) => { const v = e.target.value; setPolicyForm((p) => ({ ...p, policyCode: v })); }} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="pol-name">Name *</label>
                <input id="pol-name" className="form-input" value={policyForm.name} onChange={(e) => { const v = e.target.value; setPolicyForm((p) => ({ ...p, name: v })); }} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="pol-country">Country (Optional)</label>
                <input id="pol-country" className="form-input" maxLength={2} disabled={Boolean(editingPolicyId)} value={policyForm.countryCode} onChange={(e) => { const v = e.target.value.toUpperCase(); setPolicyForm((p) => ({ ...p, countryCode: v })); }} />
              </div>
            </div>
            {!editingPolicyId && (
              <div className="billing-grid-3">
                <div className="form-field-group">
                  <label className="field-label" htmlFor="pol-facility">Facility Scope</label>
                  <select id="pol-facility" className="form-select" value={policyForm.facilityId} onChange={(e) => { const v = e.target.value; setPolicyForm((p) => ({ ...p, facilityId: v })); }}>
                    {isSuperAdmin && <option value="">Global (All Facilities)</option>}
                    {facilities.map((f) => <option key={f.id} value={f.id}>{f.facilityCode} — {f.name}</option>)}
                  </select>
                </div>
                <div className="form-field-group">
                  <label className="field-label" htmlFor="pol-client">Client Scope</label>
                  <select id="pol-client" className="form-select" value={policyForm.clientId} onChange={(e) => { const v = e.target.value; setPolicyForm((p) => ({ ...p, clientId: v })); }}>
                    <option value="">All Clients</option>
                    {clients.map((c) => <option key={c.id} value={c.id}>{c.accountCode} — {c.companyName}</option>)}
                  </select>
                </div>
                <div className="form-field-group">
                  <label className="field-label" htmlFor="pol-carrier">Carrier Scope</label>
                  <select id="pol-carrier" className="form-select" value={policyForm.carrierMasterId} onChange={(e) => { const v = e.target.value; setPolicyForm((p) => ({ ...p, carrierMasterId: v })); }}>
                    <option value="">All Carriers</option>
                    {carriers.map((c) => <option key={c.id} value={c.id}>{c.carrierCode} — {c.name}</option>)}
                  </select>
                </div>
              </div>
            )}
            <div className="billing-grid-3">
              <div className="form-field-group">
                <label className="field-label" htmlFor="pol-eff-from">Effective From *</label>
                <input id="pol-eff-from" type="date" className="form-input" value={policyForm.effectiveFromUtc} onChange={(e) => { const v = e.target.value; setPolicyForm((p) => ({ ...p, effectiveFromUtc: v })); }} required />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="pol-eff-to">Effective To (Optional)</label>
                <input id="pol-eff-to" type="date" className="form-input" value={policyForm.effectiveToUtc} onChange={(e) => { const v = e.target.value; setPolicyForm((p) => ({ ...p, effectiveToUtc: v })); }} />
              </div>
              <div className="form-field-group">
                <label className="field-label" htmlFor="pol-vcts-thresh">VCTS Threshold (Optional)</label>
                <input id="pol-vcts-thresh" type="number" step="0.01" min="0" className="form-input" value={policyForm.vctsConsignmentThresholdAmount} onChange={(e) => { const v = e.target.value; setPolicyForm((p) => ({ ...p, vctsConsignmentThresholdAmount: v })); }} />
              </div>
            </div>
            <div className="billing-grid-2">
              <label><input type="checkbox" checked={policyForm.requireDriverProfile} onChange={(e) => setPolicyForm((p) => ({ ...p, requireDriverProfile: e.target.checked }))} /> Require Driver Profile</label>
              <label><input type="checkbox" checked={policyForm.requireVehicleAssignment} onChange={(e) => setPolicyForm((p) => ({ ...p, requireVehicleAssignment: e.target.checked }))} /> Require Vehicle Assignment</label>
              <label><input type="checkbox" checked={policyForm.enforceVehicleCapacity} onChange={(e) => setPolicyForm((p) => ({ ...p, enforceVehicleCapacity: e.target.checked }))} /> Enforce Vehicle Capacity</label>
              <label><input type="checkbox" checked={policyForm.requireBillOfLadingBeforeDispatch} onChange={(e) => setPolicyForm((p) => ({ ...p, requireBillOfLadingBeforeDispatch: e.target.checked }))} /> Require BOL Before Dispatch</label>
              <label><input type="checkbox" checked={policyForm.requireCustodyAcknowledgment} onChange={(e) => setPolicyForm((p) => ({ ...p, requireCustodyAcknowledgment: e.target.checked }))} /> Require Custody Acknowledgment</label>
              <label><input type="checkbox" checked={policyForm.enableConditionalVcts} onChange={(e) => setPolicyForm((p) => ({ ...p, enableConditionalVcts: e.target.checked }))} /> Enable Conditional Nepal VCTS Readiness</label>
              <label><input type="checkbox" checked={policyForm.blockDispatchOnMissingVctsData} onChange={(e) => setPolicyForm((p) => ({ ...p, blockDispatchOnMissingVctsData: e.target.checked }))} /> Block Dispatch on Missing VCTS Data</label>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="pol-notes">Notes</label>
              <input id="pol-notes" className="form-input" value={policyForm.notes} onChange={(e) => { const v = e.target.value; setPolicyForm((p) => ({ ...p, notes: v })); }} />
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={closePolicyModal}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={busy}>{editingPolicyId ? 'Save Policy' : 'Create Policy'}</button>
            </div>
          </form>
        </Modal>
      </div>
    </PermissionGuard>
  );
};
