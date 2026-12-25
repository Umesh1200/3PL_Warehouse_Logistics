import React, { useEffect, useState } from 'react';
import { adminApi } from '../../services/adminApi';
import { RoleDto, AccessLevel, PermissionAssignmentDto, formatAccessLevel, normalizeAccessLevel } from '../../types/auth';
import { PermissionGuard } from '../../components/auth/PermissionGuard';
import '../../styles/admin-mdm.css';

const COLLAPSED_PERM_LIMIT = 6;

export const RolesPage: React.FC = () => {
  const [roles, setRoles] = useState<RoleDto[]>([]);
  const [allPermissions, setAllPermissions] = useState<string[]>([]);
  const [isLoading, setIsLoading] = useState<boolean>(true);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  // Manage Permissions Modal State
  const [editingRole, setEditingRole] = useState<RoleDto | null>(null);
  const [selectedPermissions, setSelectedPermissions] = useState<string[]>([]);
  const [permissionLevels, setPermissionLevels] = useState<Record<string, AccessLevel>>({});
  const [selectedAccessLevel, setSelectedAccessLevel] = useState<AccessLevel>(AccessLevel.Read);
  const [isSaving, setIsSaving] = useState<boolean>(false);
  const [modalError, setModalError] = useState<string | null>(null);
  const [expandedRoleIds, setExpandedRoleIds] = useState<Record<string, boolean>>({});
  const [permSearch, setPermSearch] = useState<string>('');

  const loadData = async () => {
    setIsLoading(true);
    setErrorMessage(null);
    try {
      const [rolesResult, permsResult] = await Promise.all([
        adminApi.getRoles(),
        adminApi.getPermissions(),
      ]);
      setRoles(rolesResult || []);
      setAllPermissions(permsResult || []);
    } catch (err: any) {
      setErrorMessage(err?.message || 'Failed to load roles and permissions');
    } finally {
      setIsLoading(false);
    }
  };

  useEffect(() => {
    loadData();
  }, []);

  const openPermissionModal = (role: RoleDto) => {
    setEditingRole(role);
    const existingPermKeys: string[] = [];
    const initialLevels: Record<string, AccessLevel> = {};
    (role.permissions || []).forEach((p: any) => {
      const key = typeof p === 'string' ? p : p?.permissionKey;
      const rawLevel = typeof p === 'object' && p?.accessLevel !== undefined ? p.accessLevel : AccessLevel.Read;
      if (key) {
        existingPermKeys.push(key);
        initialLevels[key] = normalizeAccessLevel(rawLevel);
      }
    });
    setSelectedPermissions(existingPermKeys);
    setPermissionLevels(initialLevels);
    setSelectedAccessLevel(AccessLevel.Read);
    setPermSearch('');
    setModalError(null);
  };

  const closePermissionModal = () => {
    setEditingRole(null);
    setSelectedPermissions([]);
    setPermissionLevels({});
    setPermSearch('');
    setModalError(null);
  };

  useEffect(() => {
    if (!editingRole) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && !isSaving) {
        closePermissionModal();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [editingRole, isSaving]);

  const toggleRoleExpanded = (roleId: string | number) => {
    const key = String(roleId);
    setExpandedRoleIds((prev) => ({ ...prev, [key]: !prev[key] }));
  };

  const togglePermission = (perm: string) => {
    setSelectedPermissions((prev) => {
      if (prev.includes(perm)) {
        return prev.filter((p) => p !== perm);
      } else {
        setPermissionLevels((lvl) => ({
          ...lvl,
          [perm]: lvl[perm] !== undefined ? normalizeAccessLevel(lvl[perm]) : selectedAccessLevel,
        }));
        return [...prev, perm];
      }
    });
  };

  const updatePermissionLevel = (perm: string, level: any) => {
    setPermissionLevels((prev) => ({
      ...prev,
      [perm]: normalizeAccessLevel(level),
    }));
  };

  const handleSavePermissions = async () => {
    if (!editingRole) return;
    setIsSaving(true);
    setModalError(null);

    // Map selected permissions to PermissionAssignmentDto preserving their exact normalized accessLevel
    const assignments: PermissionAssignmentDto[] = selectedPermissions.map((p) => ({
      permissionKey: p,
      accessLevel: normalizeAccessLevel(permissionLevels[p] ?? selectedAccessLevel),
    }));

    try {
      await adminApi.assignRolePermissions(editingRole.id, assignments);
      setRoles((prev) =>
        prev.map((r) =>
          r.id === editingRole.id
            ? {
                ...r,
                permissions: assignments.map((a, idx) => ({
                  id: idx + 1,
                  permissionKey: a.permissionKey,
                  accessLevel: a.accessLevel,
                })),
              }
            : r
        )
      );
      closePermissionModal();
    } catch (err: any) {
      setModalError(err?.message || 'Failed to update role permissions');
    } finally {
      setIsSaving(false);
    }
  };

  return (
    <PermissionGuard requiredPermission="roles:view">
      <div className="roles-page">
        <div className="card">
          <div className="card-header">
            <div>
              <h2 className="card-title">Roles & Access Control Matrix</h2>
              <p className="card-subtitle">
                Inspect system roles and configure fine-grained permission assignments.
              </p>
            </div>
            <button type="button" className="btn btn-secondary" onClick={loadData}>
              Refresh
            </button>
          </div>

          {errorMessage && (
            <div className="alert-notice alert-danger" role="alert">
              {errorMessage}
            </div>
          )}

          {isLoading ? (
            <div className="table-loading" role="status">
              Loading security roles catalog...
            </div>
          ) : (
            <div
              className="table-responsive"
              tabIndex={0}
              role="region"
              aria-label="Roles and access control table"
            >
              <table className="data-table">
                <thead>
                  <tr>
                    <th>Role</th>
                    <th>Description</th>
                    <th>Grants Count</th>
                    <th>Assigned Permissions</th>
                    <th>Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {roles.length === 0 ? (
                    <tr>
                      <td colSpan={5} className="empty-cell">
                        No roles configured.
                      </td>
                    </tr>
                  ) : (
                    roles.map((role) => {
                      const displayRoleName = role.roleName || role.name || `Role #${role.id}`;
                      return (
                        <tr key={role.id}>
                          <td>
                            <span className="role-title">{displayRoleName}</span>
                          </td>
                          <td>
                            <span className="role-desc-text">{role.description}</span>
                          </td>
                          <td>
                            <span className="badge badge-info">{role.permissions?.length || 0}</span>
                          </td>
                          <td>
                            <div className="perms-chip-wrap">
                              {role.permissions && role.permissions.length > 0 ? (
                                (() => {
                                  const isExpanded = Boolean(expandedRoleIds[String(role.id)]);
                                  const totalPerms = role.permissions.length;
                                  const visiblePerms = isExpanded
                                    ? role.permissions
                                    : role.permissions.slice(0, COLLAPSED_PERM_LIMIT);
                                  const hiddenCount = totalPerms - visiblePerms.length;
                                  return (
                                    <>
                                      {visiblePerms.map((p: any, idx) => {
                                        const permKey = typeof p === 'string' ? p : p.permissionKey;
                                        const accessLabel =
                                          typeof p === 'object' && p.accessLevel
                                            ? ` (${formatAccessLevel(p.accessLevel)})`
                                            : '';
                                        return (
                                          <span key={`${permKey}-${idx}`} className="perm-chip">
                                            {permKey}{accessLabel}
                                          </span>
                                        );
                                      })}
                                      {totalPerms > COLLAPSED_PERM_LIMIT && (
                                        <button
                                          type="button"
                                          className="perm-expand-btn"
                                          aria-expanded={isExpanded}
                                          onClick={() => toggleRoleExpanded(role.id)}
                                          data-testid={`toggle-perms-${role.id}`}
                                        >
                                          {isExpanded ? 'Show less' : `+${hiddenCount} more`}
                                        </button>
                                      )}
                                    </>
                                  );
                                })()
                              ) : (
                                <span className="no-perms">No explicit grants</span>
                              )}
                            </div>
                          </td>
                          <td>
                            <button
                              type="button"
                              className="btn-action"
                              onClick={() => openPermissionModal(role)}
                              aria-label={`Configure permissions for ${displayRoleName}`}
                            >
                              Configure
                            </button>
                          </td>
                        </tr>
                      );
                    })
                  )}
                </tbody>
              </table>
            </div>
          )}
        </div>

        {/* Configure Permissions Modal */}
        {editingRole && (
          <div className="modal-backdrop" onClick={closePermissionModal} role="dialog" aria-modal="true">
            <div className="modal-card modal-card-wide" onClick={(e) => e.stopPropagation()}>
              <div className="modal-header">
                <div>
                  <h3 className="modal-title">
                    Configure Permissions &mdash; {editingRole.roleName || editingRole.name}
                  </h3>
                  <p className="modal-sub">{editingRole.description}</p>
                </div>
                <button
                  type="button"
                  className="modal-close-icon"
                  onClick={closePermissionModal}
                  aria-label="Close dialog"
                >
                  &times;
                </button>
              </div>

              {modalError && (
                <div className="alert-notice alert-danger" role="alert">
                  {modalError}
                </div>
              )}

              <div className="modal-body modal-scrollable">
                <div className="access-level-picker">
                  <label htmlFor="access-level-select">Default Access Level for Assigned Grants:</label>
                  <select
                    id="access-level-select"
                    className="form-control access-select"
                    value={normalizeAccessLevel(selectedAccessLevel)}
                    onChange={(e) => setSelectedAccessLevel(normalizeAccessLevel(Number(e.target.value)))}
                  >
                    <option value={AccessLevel.Read}>Read (1)</option>
                    <option value={AccessLevel.Write}>Write (2)</option>
                    <option value={AccessLevel.Admin}>Admin (3)</option>
                    <option value={AccessLevel.Execute}>Execute (4)</option>
                  </select>
                </div>

                <div className="perm-modal-search-row">
                  <input
                    type="search"
                    className="perm-modal-search"
                    placeholder="Filter permissions..."
                    aria-label="Filter permissions"
                    value={permSearch}
                    onChange={(e) => setPermSearch(e.target.value)}
                    data-testid="role-perm-search"
                  />
                </div>

                <div className="perms-grid">
                  {allPermissions
                    .filter((perm) => !permSearch.trim() || perm.toLowerCase().includes(permSearch.trim().toLowerCase()))
                    .map((perm) => {
                    const isChecked = selectedPermissions.includes(perm);
                    const currentLevel = normalizeAccessLevel(permissionLevels[perm] ?? selectedAccessLevel);
                    return (
                      <div key={perm} className={`perm-card-check ${isChecked ? 'selected' : ''}`}>
                        <label className="perm-card-label">
                          <input
                            type="checkbox"
                            checked={isChecked}
                            onChange={() => togglePermission(perm)}
                            disabled={isSaving}
                          />
                          <span className="perm-key-text">{perm}</span>
                        </label>
                        {isChecked && (
                          <div className="perm-level-inline" onClick={(e) => e.stopPropagation()}>
                            <select
                              aria-label={`Access level for ${perm}`}
                              className="form-control access-level-mini-select"
                              value={currentLevel}
                              onChange={(e) => updatePermissionLevel(perm, normalizeAccessLevel(Number(e.target.value)))}
                              disabled={isSaving}
                            >
                              <option value={AccessLevel.Read}>Read (1)</option>
                              <option value={AccessLevel.Write}>Write (2)</option>
                              <option value={AccessLevel.Admin}>Admin (3)</option>
                              <option value={AccessLevel.Execute}>Execute (4)</option>
                            </select>
                          </div>
                        )}
                      </div>
                    );
                  })}
                </div>
              </div>

              <div className="modal-footer">
                <button
                  type="button"
                  className="btn btn-secondary"
                  onClick={closePermissionModal}
                  disabled={isSaving}
                >
                  Cancel
                </button>
                <button
                  type="button"
                  className="btn btn-primary"
                  onClick={handleSavePermissions}
                  disabled={isSaving}
                >
                  {isSaving ? 'Updating...' : `Save ${selectedPermissions.length} Grants`}
                </button>
              </div>
            </div>
          </div>
        )}

      </div>
    </PermissionGuard>
  );
};
