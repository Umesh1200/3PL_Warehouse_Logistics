import React from 'react';
import { DynamicEntityPage } from '../../components/dynamic/DynamicEntityPage';
import { PermissionGuard } from '../../components/auth/PermissionGuard';
import { useAuth } from '../../context/AuthContext';
import { useRouter } from '../../context/RouterContext';
import { UserType, normalizeUserTypeStrict } from '../../types/auth';
import '../../styles/admin-mdm.css';

export interface MetadataAdminPageProps {
  entityName: string;
  requiredPermissions: string[];
  allowedUserTypes?: UserType[];
}

export const MetadataAdminPage: React.FC<MetadataAdminPageProps> = ({
  entityName,
  requiredPermissions,
  allowedUserTypes,
}) => {
  const { user } = useAuth();
  const { navigate } = useRouter();
  const resolvedType = user ? normalizeUserTypeStrict(user.userType) : null;

  if (
    allowedUserTypes &&
    allowedUserTypes.length > 0 &&
    (!resolvedType || !allowedUserTypes.includes(resolvedType))
  ) {
    return (
      <div className="forbidden-card" role="alert" data-testid="route-forbidden-card">
        <div className="forbidden-badge">403 FORBIDDEN</div>
        <h2>Access Denied</h2>
        <p className="forbidden-desc">
          Your account type (<code>{resolvedType || 'Unknown'}</code>) is not authorized to access{' '}
          <strong>{entityName}</strong> administration.
        </p>
        <button
          type="button"
          className="btn btn-primary"
          onClick={() => navigate('/app/dashboard')}
        >
          Return to Dashboard
        </button>
      </div>
    );
  }

  return (
    <PermissionGuard requiredPermissions={requiredPermissions}>
      <DynamicEntityPage entityName={entityName} />
    </PermissionGuard>
  );
};
