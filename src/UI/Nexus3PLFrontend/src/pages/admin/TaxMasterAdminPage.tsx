import React, { useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { PermissionGuard } from '../../components/auth/PermissionGuard';
import { TaxMastersPanel, TaxMastersSection } from '../../components/billing/TaxMastersPanel';
import { adminApi } from '../../services/adminApi';

interface ClientOption {
  id: string;
  accountCode: string;
  companyName: string;
}
import { UserType } from '../../types/auth';
import '../../styles/billing.css';

interface TaxMasterAdminPageProps {
  section: TaxMastersSection;
  requiredPermissions: string[];
  allowedUserTypes?: UserType[];
}

export const TaxMasterAdminPage: React.FC<TaxMasterAdminPageProps> = ({
  section,
  requiredPermissions,
  allowedUserTypes,
}) => {
  const { user, isStaff, isClient } = useAuth();
  const [clients, setClients] = useState<ClientOption[]>([]);
  const [selectedClientId, setSelectedClientId] = useState<string>(isClient && user?.tenantId ? user.tenantId : '');
  const [scopeGen, setScopeGen] = useState(1);

  React.useEffect(() => {
    if (section !== 'profiles' || !isStaff) return;
    const ac = new AbortController();
    adminApi
      .getClients({ pageSize: 100 }, ac.signal)
      .then((res) => setClients(res.items ?? []))
      .catch(() => setClients([]));
    return () => ac.abort();
  }, [section, isStaff]);

  const userTypeOk =
    !allowedUserTypes ||
    allowedUserTypes.length === 0 ||
    (user && allowedUserTypes.includes(user.userType as UserType));

  if (!userTypeOk) {
    return (
      <div className="forbidden-card" role="alert">
        <h2>403 Forbidden</h2>
        <p>Your account type does not have access to this administration workspace.</p>
      </div>
    );
  }

  return (
    <PermissionGuard requiredPermissions={requiredPermissions}>
      <div className="billing-workbench">
        {section === 'profiles' && isStaff && (
          <div className="billing-scope-bar">
            <div className="billing-scope-field">
              <label className="field-label" htmlFor="tax-profile-client-select">Client Tenant Filter</label>
              <select
                id="tax-profile-client-select"
                className="form-select"
                value={selectedClientId}
                onChange={(e) => {
                  setSelectedClientId(e.target.value);
                  setScopeGen((g) => g + 1);
                }}
              >
                <option value="">All Authorized Clients</option>
                {clients.map((c) => (
                  <option key={c.id} value={c.id}>{c.accountCode} — {c.companyName}</option>
                ))}
              </select>
            </div>
          </div>
        )}
        <TaxMastersPanel
          clientId={isClient ? (user?.tenantId ?? null) : (selectedClientId || null)}
          scopeGeneration={scopeGen}
          initialSection={section}
          singleSectionMode
        />
      </div>
    </PermissionGuard>
  );
};
