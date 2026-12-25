import React from 'react';
import { useAuth } from '../../context/AuthContext';
import { useRouter } from '../../context/RouterContext';
import { Button, ForbiddenState } from '../ui';

interface PermissionGuardProps {
  children: React.ReactNode;
  requiredPermission?: string;
  requiredPermissions?: string[];
  fallback?: React.ReactNode;
}

export const PermissionGuard: React.FC<PermissionGuardProps> = ({
  children,
  requiredPermission,
  requiredPermissions,
  fallback,
}) => {
  const { hasPermission, hasAnyPermission, user } = useAuth();
  const { navigate } = useRouter();

  const isAuthorized = (() => {
    if (!user) return false;
    if (requiredPermission && !hasPermission(requiredPermission)) {
      return false;
    }
    if (requiredPermissions && requiredPermissions.length > 0 && !hasAnyPermission(requiredPermissions)) {
      return false;
    }
    return true;
  })();

  if (!isAuthorized) {
    if (fallback) return <>{fallback}</>;

    return (
      <ForbiddenState
        badge="403 FORBIDDEN"
        title="Access Denied"
        subtext="Please contact your 3PL platform administrator to request role reassignment or elevated authorization."
        action={
          <Button variant="primary" onClick={() => navigate('/app/dashboard')}>
            Return to Dashboard
          </Button>
        }
      >
        Your account does not possess the required security permission grant (
        <code>{requiredPermission || requiredPermissions?.join(' or ')}</code>) to access this enterprise module.
      </ForbiddenState>
    );
  }

  return <>{children}</>;
};
