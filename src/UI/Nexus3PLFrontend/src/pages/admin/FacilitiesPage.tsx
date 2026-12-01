import React from 'react';
import { DynamicEntityPage } from '../../components/dynamic/DynamicEntityPage';
import { PermissionGuard } from '../../components/auth/PermissionGuard';

export const FacilitiesPage: React.FC = () => {
  return (
    <PermissionGuard requiredPermission="facilities:view">
      <DynamicEntityPage entityName="Facility" />
    </PermissionGuard>
  );
};
