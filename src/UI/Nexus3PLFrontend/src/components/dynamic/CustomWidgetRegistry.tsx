import React, { useEffect, useRef, useState } from 'react';
import { apiClient, ApiError } from '../../services/apiClient';
import { useFacility } from '../../context/FacilityContext';
import { AppIcon } from '../common/AppIcon';
import { StatusBadge } from '../common/StatusBadge';

/**
 * Guards async child-resource widget callbacks against unmount or parent entity/scope changes.
 */
function useScopedWidgetGuard(entityId: unknown, scopeKey?: string) {
  const genRef = useRef(0);
  const mountedRef = useRef(true);

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
      genRef.current += 1;
    };
  }, []);

  useEffect(() => {
    genRef.current += 1;
  }, [entityId, scopeKey]);

  return {
    capture: () => genRef.current,
    isCurrent: (capturedGen: number) => mountedRef.current && capturedGen === genRef.current,
  };
}

export interface CustomWidgetProps {
  widgetName: string;
  entityData: Record<string, any>;
  onRefreshParent?: () => void;
}

const FacilityActiveSwitcherWidget: React.FC<{ entityData: Record<string, any> }> = ({ entityData }) => {
  const { activeFacility, facilities, setActiveFacility } = useFacility();
  const isCurrent = activeFacility?.id === entityData.id;

  const handleSelect = () => {
    const matched = facilities.find((f) => f.id === entityData.id);
    if (matched) {
      setActiveFacility(matched);
    }
  };

  return (
    <div className="widget-box" data-testid="widget-facility-switcher">
      <div className="widget-row">
        <div>
          <strong>Active Warehouse Context</strong>
          <p className="widget-subtext">
            {isCurrent
              ? `Currently operating in ${entityData.facilityCode} (${entityData.timezone}).`
              : `Switch your active workspace context to ${entityData.facilityCode || entityData.name}.`}
          </p>
        </div>
        {isCurrent ? (
          <StatusBadge label="Active Workspace" variant="success" />
        ) : (
          <button
            type="button"
            className="btn btn-outline"
            onClick={handleSelect}
            data-testid="switch-active-facility-btn"
          >
            <AppIcon name="Compass" size="sm" />
            <span>Set Active Facility</span>
          </button>
        )}
      </div>
    </div>
  );
};

const LocationProfilesEditorWidget: React.FC<{ entityData: Record<string, any>; onRefreshParent?: () => void }> = ({
  entityData,
  onRefreshParent,
}) => {
  const locId = entityData.id;
  const { activeFacility } = useFacility();
  const guard = useScopedWidgetGuard(locId, activeFacility?.id);
  const [storage, setStorage] = useState({
    dedicatedClientId: entityData.storageProfile?.dedicatedClientId ?? '',
    maxHandlingUnits: entityData.storageProfile?.maxHandlingUnits ?? '',
    allowMixedSku: entityData.storageProfile?.allowMixedSku ?? true,
    allowMixedLot: entityData.storageProfile?.allowMixedLot ?? true,
    isPutawayAllowed: entityData.storageProfile?.isPutawayAllowed ?? true,
    isHazmatApproved: entityData.storageProfile?.isHazmatApproved ?? false,
    allowedHazardClassesCsv: entityData.storageProfile?.allowedHazardClassesCsv ?? '',
  });
  const [eqType, setEqType] = useState('Forklift');
  const [msg, setMsg] = useState<{ type: 'success' | 'error'; text: string } | null>(null);
  const [busy, setBusy] = useState(false);

  const saveStorageProfile = async () => {
    const myGen = guard.capture();
    setBusy(true);
    setMsg(null);
    try {
      await apiClient(`/api/v1/locations/${locId}/storage-profile`, {
        method: 'PUT',
        body: JSON.stringify({
          dedicatedClientId: storage.dedicatedClientId || null,
          maxHandlingUnits: storage.maxHandlingUnits === '' ? null : Number(storage.maxHandlingUnits),
          allowMixedSku: Boolean(storage.allowMixedSku),
          allowMixedLot: Boolean(storage.allowMixedLot),
          isPutawayAllowed: Boolean(storage.isPutawayAllowed),
          isHazmatApproved: Boolean(storage.isHazmatApproved),
          allowedHazardClassesCsv: storage.isHazmatApproved ? storage.allowedHazardClassesCsv || null : null,
        }),
      });
      if (!guard.isCurrent(myGen)) return;
      setMsg({ type: 'success', text: 'Storage profile saved.' });
      onRefreshParent?.();
    } catch (e: any) {
      if (!guard.isCurrent(myGen)) return;
      setMsg({ type: 'error', text: e?.data?.detail || e?.message || 'Failed to save storage profile.' });
    } finally {
      if (guard.isCurrent(myGen)) setBusy(false);
    }
  };

  const addEquipmentReq = async () => {
    const myGen = guard.capture();
    setBusy(true);
    setMsg(null);
    try {
      await apiClient(`/api/v1/locations/${locId}/equipment-requirements`, {
        method: 'POST',
        body: JSON.stringify({ equipmentType: eqType, isMandatory: false }),
      });
      if (!guard.isCurrent(myGen)) return;
      setMsg({ type: 'success', text: `Advisory equipment requirement '${eqType}' added.` });
      onRefreshParent?.();
    } catch (e: any) {
      if (!guard.isCurrent(myGen)) return;
      setMsg({ type: 'error', text: e?.data?.detail || e?.message || 'Failed to add equipment requirement.' });
    } finally {
      if (guard.isCurrent(myGen)) setBusy(false);
    }
  };

  const removeEquipmentReq = async (reqId: string) => {
    const myGen = guard.capture();
    setBusy(true);
    setMsg(null);
    try {
      await apiClient(`/api/v1/locations/${locId}/equipment-requirements/${reqId}`, { method: 'DELETE' });
      if (!guard.isCurrent(myGen)) return;
      setMsg({ type: 'success', text: 'Equipment requirement removed.' });
      onRefreshParent?.();
    } catch (e: any) {
      if (!guard.isCurrent(myGen)) return;
      setMsg({ type: 'error', text: e?.message || 'Failed to remove requirement.' });
    } finally {
      if (guard.isCurrent(myGen)) setBusy(false);
    }
  };

  const eqList: any[] = Array.isArray(entityData.equipmentRequirements) ? entityData.equipmentRequirements : [];

  return (
    <div className="widget-box" data-testid="widget-location-profiles">
      {msg && <div className={`widget-alert ${msg.type === 'error' ? 'widget-alert-err' : 'widget-alert-ok'}`}>{msg.text}</div>}
      <div className="widget-subgrid">
        <label className="widget-check">
          <input type="checkbox" checked={storage.allowMixedSku} onChange={(e) => setStorage((s) => ({ ...s, allowMixedSku: e.target.checked }))} />
          <span>Allow Mixed SKU</span>
        </label>
        <label className="widget-check">
          <input type="checkbox" checked={storage.allowMixedLot} onChange={(e) => setStorage((s) => ({ ...s, allowMixedLot: e.target.checked }))} />
          <span>Allow Mixed Lot</span>
        </label>
        <label className="widget-check">
          <input type="checkbox" checked={storage.isPutawayAllowed} onChange={(e) => setStorage((s) => ({ ...s, isPutawayAllowed: e.target.checked }))} />
          <span>Putaway Allowed</span>
        </label>
        <label className="widget-check">
          <input type="checkbox" checked={storage.isHazmatApproved} onChange={(e) => setStorage((s) => ({ ...s, isHazmatApproved: e.target.checked }))} />
          <span>Hazmat Approved</span>
        </label>
      </div>
      {storage.isHazmatApproved && (
        <input
          type="text"
          className="form-input"
          placeholder="Allowed hazard classes CSV (e.g. Flammable,Corrosive)"
          value={storage.allowedHazardClassesCsv}
          onChange={(e) => setStorage((s) => ({ ...s, allowedHazardClassesCsv: e.target.value }))}
        />
      )}
      <div className="widget-actions-end">
        <button type="button" className="btn btn-secondary" onClick={saveStorageProfile} disabled={busy}>
          Save Storage Profile
        </button>
      </div>

      <div className="widget-divider" />
      <div className="widget-row">
        <select className="form-select" value={eqType} onChange={(e) => setEqType(e.target.value)} aria-label="Advisory equipment type">
          <option value="Forklift">Forklift</option>
          <option value="ReachTruck">Reach Truck</option>
          <option value="OrderPicker">Order Picker</option>
          <option value="HandPalletJack">Hand Pallet Jack</option>
          <option value="ElectricPalletJack">Electric Pallet Jack</option>
        </select>
        <button type="button" className="btn btn-outline" onClick={addEquipmentReq} disabled={busy}>
          + Add Advisory Equipment
        </button>
      </div>
      {eqList.length > 0 && (
        <ul className="widget-list">
          {eqList.map((eq) => (
            <li key={eq.id} className="widget-list-item">
              <span>{eq.equipmentType} (Advisory)</span>
              <button type="button" className="btn-row-action btn-row-danger" onClick={() => removeEquipmentReq(eq.id)}>
                Remove
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
};

const CustomerAddressesEditorWidget: React.FC<{ entityData: Record<string, any>; onRefreshParent?: () => void }> = ({
  entityData,
  onRefreshParent,
}) => {
  const customerId = entityData.id;
  const clientId = entityData.clientId;
  const guard = useScopedWidgetGuard(customerId, String(clientId ?? ''));
  const [addresses, setAddresses] = useState<any[]>(Array.isArray(entityData.addresses) ? entityData.addresses : []);
  const [draft, setDraft] = useState({ addressType: 'Delivery', label: '', addressLine1: '', city: '', countryCode: 'US', postalCode: '' });
  const [msg, setMsg] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    setAddresses(Array.isArray(entityData.addresses) ? entityData.addresses : []);
  }, [entityData.addresses]);

  const handleAdd = async () => {
    if (!draft.addressLine1.trim() || !draft.city.trim()) {
      setMsg('Address Line 1 and City are required.');
      return;
    }
    const myGen = guard.capture();
    setBusy(true);
    setMsg(null);
    try {
      const created = await apiClient<any>(`/api/v1/customers/${customerId}/addresses`, {
        method: 'POST',
        body: JSON.stringify({
          customerId,
          clientId,
          addressType: draft.addressType,
          label: draft.label || null,
          addressLine1: draft.addressLine1.trim(),
          city: draft.city.trim(),
          countryCode: draft.countryCode.trim().toUpperCase(),
          postalCode: draft.postalCode || null,
          isDefault: addresses.length === 0,
        }),
      });
      if (!guard.isCurrent(myGen)) return;
      setAddresses((prev) => [...prev, created]);
      setDraft({ addressType: 'Delivery', label: '', addressLine1: '', city: '', countryCode: 'US', postalCode: '' });
      onRefreshParent?.();
    } catch (e: any) {
      if (!guard.isCurrent(myGen)) return;
      setMsg(e?.data?.detail || e?.message || 'Failed to add customer address.');
    } finally {
      if (guard.isCurrent(myGen)) setBusy(false);
    }
  };

  const handleDelete = async (addrId: string) => {
    const myGen = guard.capture();
    setBusy(true);
    setMsg(null);
    try {
      await apiClient(`/api/v1/customers/${customerId}/addresses/${addrId}?clientId=${clientId}`, { method: 'DELETE' });
      if (!guard.isCurrent(myGen)) return;
      setAddresses((prev) => prev.filter((a) => a.id !== addrId));
      onRefreshParent?.();
    } catch (e: any) {
      if (!guard.isCurrent(myGen)) return;
      setMsg(e?.message || 'Failed to remove address.');
    } finally {
      if (guard.isCurrent(myGen)) setBusy(false);
    }
  };

  return (
    <div className="widget-box" data-testid="widget-customer-addresses">
      {msg && <div className="widget-alert widget-alert-err">{msg}</div>}
      {addresses.length > 0 && (
        <ul className="widget-list">
          {addresses.map((a) => (
            <li key={a.id} className="widget-list-item">
              <span>
                <strong>{a.label || a.addressType}</strong>: {a.addressLine1}, {a.city} ({a.countryCode})
              </span>
              <button type="button" className="btn-row-action btn-row-danger" onClick={() => handleDelete(a.id)} disabled={busy}>
                Remove
              </button>
            </li>
          ))}
        </ul>
      )}
      <div className="widget-subgrid">
        <input className="form-input" placeholder="Site Label" value={draft.label} onChange={(e) => setDraft((d) => ({ ...d, label: e.target.value }))} />
        <input className="form-input" placeholder="Address Line 1 *" value={draft.addressLine1} onChange={(e) => setDraft((d) => ({ ...d, addressLine1: e.target.value }))} />
        <input className="form-input" placeholder="City *" value={draft.city} onChange={(e) => setDraft((d) => ({ ...d, city: e.target.value }))} />
        <input className="form-input code-font" placeholder="Country ISO-2" maxLength={2} value={draft.countryCode} onChange={(e) => setDraft((d) => ({ ...d, countryCode: e.target.value.toUpperCase() }))} />
      </div>
      <div className="widget-actions-end">
        <button type="button" className="btn btn-outline" onClick={handleAdd} disabled={busy}>
          + Add Customer Address
        </button>
      </div>
    </div>
  );
};

const SupplierContactsEditorWidget: React.FC<{ entityData: Record<string, any>; onRefreshParent?: () => void }> = ({
  entityData,
  onRefreshParent,
}) => {
  const supplierId = entityData.id;
  const clientId = entityData.clientId;
  const guard = useScopedWidgetGuard(supplierId, String(clientId ?? ''));
  const [contacts, setContacts] = useState<any[]>(Array.isArray(entityData.contacts) ? entityData.contacts : []);
  const [draft, setDraft] = useState({ firstName: '', lastName: '', email: '', phone: '', roleTitle: '' });
  const [msg, setMsg] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    setContacts(Array.isArray(entityData.contacts) ? entityData.contacts : []);
  }, [entityData.contacts]);

  const handleAdd = async () => {
    if (!draft.firstName.trim() || !draft.lastName.trim() || !draft.email.trim()) {
      setMsg('First name, last name, and email are required.');
      return;
    }
    const myGen = guard.capture();
    setBusy(true);
    setMsg(null);
    try {
      const created = await apiClient<any>(`/api/v1/suppliers/${supplierId}/contacts`, {
        method: 'POST',
        body: JSON.stringify({
          supplierId,
          clientId,
          firstName: draft.firstName.trim(),
          lastName: draft.lastName.trim(),
          email: draft.email.trim(),
          phone: draft.phone || null,
          roleTitle: draft.roleTitle || null,
          isPrimary: contacts.length === 0,
        }),
      });
      if (!guard.isCurrent(myGen)) return;
      setContacts((prev) => [...prev, created]);
      setDraft({ firstName: '', lastName: '', email: '', phone: '', roleTitle: '' });
      onRefreshParent?.();
    } catch (e: any) {
      if (!guard.isCurrent(myGen)) return;
      setMsg(e?.data?.detail || e?.message || 'Failed to add supplier contact.');
    } finally {
      if (guard.isCurrent(myGen)) setBusy(false);
    }
  };

  const handleDelete = async (contactId: string) => {
    const myGen = guard.capture();
    setBusy(true);
    setMsg(null);
    try {
      await apiClient(`/api/v1/suppliers/${supplierId}/contacts/${contactId}?clientId=${clientId}`, { method: 'DELETE' });
      if (!guard.isCurrent(myGen)) return;
      setContacts((prev) => prev.filter((c) => c.id !== contactId));
      onRefreshParent?.();
    } catch (e: any) {
      if (!guard.isCurrent(myGen)) return;
      setMsg(e?.message || 'Failed to remove contact.');
    } finally {
      if (guard.isCurrent(myGen)) setBusy(false);
    }
  };

  return (
    <div className="widget-box" data-testid="widget-supplier-contacts">
      {msg && <div className="widget-alert widget-alert-err">{msg}</div>}
      {contacts.length > 0 && (
        <ul className="widget-list">
          {contacts.map((c) => (
            <li key={c.id} className="widget-list-item">
              <span>
                <strong>{c.firstName} {c.lastName}</strong> ({c.email})
              </span>
              <button type="button" className="btn-row-action btn-row-danger" onClick={() => handleDelete(c.id)} disabled={busy}>
                Remove
              </button>
            </li>
          ))}
        </ul>
      )}
      <div className="widget-subgrid">
        <input className="form-input" placeholder="First Name *" value={draft.firstName} onChange={(e) => setDraft((d) => ({ ...d, firstName: e.target.value }))} />
        <input className="form-input" placeholder="Last Name *" value={draft.lastName} onChange={(e) => setDraft((d) => ({ ...d, lastName: e.target.value }))} />
        <input className="form-input" placeholder="Email *" type="email" value={draft.email} onChange={(e) => setDraft((d) => ({ ...d, email: e.target.value }))} />
        <input className="form-input" placeholder="Role Title" value={draft.roleTitle} onChange={(e) => setDraft((d) => ({ ...d, roleTitle: e.target.value }))} />
      </div>
      <div className="widget-actions-end">
        <button type="button" className="btn btn-outline" onClick={handleAdd} disabled={busy}>
          + Add Supplier Contact
        </button>
      </div>
    </div>
  );
};

const ItemSubResourcesEditorWidget: React.FC<{ entityData: Record<string, any>; onRefreshParent?: () => void }> = ({
  entityData,
  onRefreshParent,
}) => {
  const itemId = entityData.id;
  const clientId = entityData.clientId;
  const { activeFacility } = useFacility();
  const guard = useScopedWidgetGuard(itemId, `${clientId ?? ''}:${activeFacility?.id ?? ''}`);
  const [barcodes, setBarcodes] = useState<any[]>([]);
  const [units, setUnits] = useState<any[]>([]);
  const [categories, setCategories] = useState<any[]>([]);
  const [assignedCatIds, setAssignedCatIds] = useState<number[]>(Array.isArray(entityData.categoryIds) ? entityData.categoryIds : []);
  const [newBarcode, setNewBarcode] = useState('');
  const [newUnit, setNewUnit] = useState({ unitLevel: 'Case', unitName: 'Case of 12', conversionQty: '12', weightKg: '2' });
  const [selectedCatId, setSelectedCatId] = useState('');
  const [msg, setMsg] = useState<{ type: 'success' | 'error'; text: string } | null>(null);
  const [busy, setBusy] = useState(false);

  const loadChildren = async (capturedGen?: number) => {
    const myGen = capturedGen ?? guard.capture();
    try {
      const [bc, pu, cats] = await Promise.all([
        apiClient<any[]>(`/api/v1/items/${itemId}/barcodes?clientId=${clientId}`),
        apiClient<any[]>(`/api/v1/items/${itemId}/packaging-units?clientId=${clientId}`),
        apiClient<any[]>(`/api/v1/item-categories?includeInactive=false`),
      ]);
      if (!guard.isCurrent(myGen)) return;
      setBarcodes(Array.isArray(bc) ? bc : []);
      setUnits(Array.isArray(pu) ? pu : []);
      setCategories(Array.isArray(cats) ? cats : []);
    } catch {
      // Ignore secondary load errors when user lacks optional read perms
    }
  };

  useEffect(() => {
    if (itemId && clientId) loadChildren();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [itemId, clientId]);

  const addBarcode = async () => {
    if (!newBarcode.trim()) return;
    const myGen = guard.capture();
    setBusy(true);
    setMsg(null);
    try {
      await apiClient(`/api/v1/items/${itemId}/barcodes?clientId=${clientId}`, {
        method: 'POST',
        body: JSON.stringify({
          itemId,
          clientId,
          barcodeValue: newBarcode.trim().toUpperCase(),
          symbology: 'CODE_128',
          isPrimary: false,
        }),
      });
      if (!guard.isCurrent(myGen)) return;
      setNewBarcode('');
      setMsg({ type: 'success', text: 'Barcode registered.' });
      await loadChildren(myGen);
      if (!guard.isCurrent(myGen)) return;
      onRefreshParent?.();
    } catch (e: any) {
      if (!guard.isCurrent(myGen)) return;
      setMsg({ type: 'error', text: e?.data?.detail || e?.message || 'Failed to register barcode.' });
    } finally {
      if (guard.isCurrent(myGen)) setBusy(false);
    }
  };

  const addPackagingUnit = async () => {
    const myGen = guard.capture();
    setBusy(true);
    setMsg(null);
    try {
      await apiClient(`/api/v1/items/${itemId}/packaging-units?clientId=${clientId}`, {
        method: 'POST',
        body: JSON.stringify({
          itemId,
          clientId,
          unitLevel: newUnit.unitLevel,
          unitName: newUnit.unitName,
          uomCode: entityData.baseUomCode || 'EA',
          conversionQty: Number(newUnit.conversionQty),
          weightKg: Number(newUnit.weightKg),
          lengthCm: 20,
          widthCm: 20,
          heightCm: 20,
        }),
      });
      if (!guard.isCurrent(myGen)) return;
      setMsg({ type: 'success', text: 'Packaging unit added.' });
      await loadChildren(myGen);
      if (!guard.isCurrent(myGen)) return;
      onRefreshParent?.();
    } catch (e: any) {
      if (!guard.isCurrent(myGen)) return;
      setMsg({ type: 'error', text: e?.data?.detail || e?.message || 'Failed to add packaging unit.' });
    } finally {
      if (guard.isCurrent(myGen)) setBusy(false);
    }
  };

  const toggleCategory = async (catId: number, attach: boolean) => {
    const myGen = guard.capture();
    setBusy(true);
    setMsg(null);
    try {
      await apiClient(`/api/v1/items/${itemId}/categories/${catId}?clientId=${clientId}`, {
        method: attach ? 'POST' : 'DELETE',
      });
      if (!guard.isCurrent(myGen)) return;
      setAssignedCatIds((prev) => (attach ? [...prev, catId] : prev.filter((id) => id !== catId)));
      setMsg({ type: 'success', text: attach ? 'Category mapped.' : 'Category unmapped.' });
      onRefreshParent?.();
    } catch (e: any) {
      if (!guard.isCurrent(myGen)) return;
      setMsg({ type: 'error', text: e?.data?.detail || e?.message || 'Failed to update category mapping.' });
    } finally {
      if (guard.isCurrent(myGen)) setBusy(false);
    }
  };

  return (
    <div className="widget-box" data-testid="widget-item-subresources">
      {msg && <div className={`widget-alert ${msg.type === 'error' ? 'widget-alert-err' : 'widget-alert-ok'}`}>{msg.text}</div>}
      <div className="widget-row">
        <input
          className="form-input code-font"
          placeholder="Register additional barcode..."
          value={newBarcode}
          onChange={(e) => setNewBarcode(e.target.value)}
        />
        <button type="button" className="btn btn-outline" onClick={addBarcode} disabled={busy}>
          + Add Barcode
        </button>
      </div>
      {barcodes.length > 0 && (
        <ul className="widget-list">
          {barcodes.map((b) => (
            <li key={b.id} className="widget-list-item">
              <span className="code-badge">{b.barcodeValue}</span>
              <span>{b.symbology} {b.isPrimary ? '(Primary)' : ''} {b.isActive ? '' : '(Retired)'}</span>
            </li>
          ))}
        </ul>
      )}

      <div className="widget-divider" />
      <div className="widget-subgrid">
        <select className="form-select" value={newUnit.unitLevel} onChange={(e) => setNewUnit((u) => ({ ...u, unitLevel: e.target.value }))}>
          <option value="InnerPack">InnerPack</option>
          <option value="Case">Case</option>
          <option value="MasterCarton">MasterCarton</option>
          <option value="Pallet">Pallet</option>
        </select>
        <input className="form-input" placeholder="Unit Name" value={newUnit.unitName} onChange={(e) => setNewUnit((u) => ({ ...u, unitName: e.target.value }))} />
        <input className="form-input" type="number" placeholder="Conversion Qty" value={newUnit.conversionQty} onChange={(e) => setNewUnit((u) => ({ ...u, conversionQty: e.target.value }))} />
        <button type="button" className="btn btn-outline" onClick={addPackagingUnit} disabled={busy}>
          + Add Pack Tier
        </button>
      </div>
      {units.length > 0 && (
        <ul className="widget-list">
          {units.map((u) => (
            <li key={u.id} className="widget-list-item">
              <span><strong>{u.unitLevel}</strong>: {u.unitName}</span>
              <span>{u.conversionQty} {u.uomCode}</span>
            </li>
          ))}
        </ul>
      )}

      <div className="widget-divider" />
      <div className="widget-row">
        <select className="form-select" value={selectedCatId} onChange={(e) => setSelectedCatId(e.target.value)} aria-label="Select category to assign">
          <option value="">Select category to map...</option>
          {categories.filter((c) => !assignedCatIds.includes(c.id)).map((c) => (
            <option key={c.id} value={c.id}>{c.categoryCode} — {c.categoryName}</option>
          ))}
        </select>
        <button
          type="button"
          className="btn btn-outline"
          disabled={busy || !selectedCatId}
          onClick={() => {
            if (selectedCatId) {
              toggleCategory(Number(selectedCatId), true);
              setSelectedCatId('');
            }
          }}
        >
          + Map Category
        </button>
      </div>
      {assignedCatIds.length > 0 && (
        <div className="widget-chips">
          {assignedCatIds.map((catId) => {
            const cat = categories.find((c) => c.id === catId);
            return (
              <span key={catId} className="badge badge-info">
                {cat ? `${cat.categoryCode} (${cat.categoryName})` : `Category #${catId}`}
                <button type="button" aria-label={`Unmap category ${catId}`} onClick={() => toggleCategory(catId, false)}>
                  ×
                </button>
              </span>
            );
          })}
        </div>
      )}
    </div>
  );
};

export const CustomWidgetRenderer: React.FC<CustomWidgetProps> = ({
  widgetName,
  entityData,
  onRefreshParent,
}) => {
  switch (widgetName) {
    case 'FacilityActiveSwitcher':
      return <FacilityActiveSwitcherWidget entityData={entityData} />;
    case 'LocationProfilesEditor':
      return <LocationProfilesEditorWidget entityData={entityData} onRefreshParent={onRefreshParent} />;
    case 'CustomerAddressesEditor':
      return <CustomerAddressesEditorWidget entityData={entityData} onRefreshParent={onRefreshParent} />;
    case 'SupplierContactsEditor':
      return <SupplierContactsEditorWidget entityData={entityData} onRefreshParent={onRefreshParent} />;
    case 'ItemSubResourcesEditor':
      return <ItemSubResourcesEditorWidget entityData={entityData} onRefreshParent={onRefreshParent} />;
    default:
      return null;
  }
};
