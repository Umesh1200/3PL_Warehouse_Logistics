import React, { useContext, useEffect, useState } from 'react';
import {
  ActionDefinition,
  EntitySchema,
  ListColumnDefinition,
  SchemaFilterDefinition,
} from '../../types/schema';
import { AppIcon } from '../common/AppIcon';
import { StatusBadge } from '../common/StatusBadge';
import { AuthContext } from '../../context/AuthContext';
import { useFacility } from '../../context/FacilityContext';
import { formatDate, formatDateTime, FormatterContext } from '../../utils/formatters';
import { evaluateSchemaCondition } from '../../utils/schemaConditions';

export interface DynamicListProps {
  schema: EntitySchema;
  items: any[];
  totalCount: number;
  page: number;
  pageSize: number;
  loading: boolean;
  error?: string | null;
  searchTerm?: string;
  filterValues?: Record<string, string>;
  sortBy?: string;
  sortDirection?: 'asc' | 'desc';
  onSearchChange: (term: string) => void;
  onFilterChange?: (queryParam: string, value: string) => void;
  onSortChange: (field: string) => void;
  onPageChange: (newPage: number) => void;
  onPageSizeChange?: (newSize: number) => void;
  onRefresh: () => void;
  onAction: (actionId: string, item?: any) => void;
  lookupOptionsByFilter?: Record<string, Array<{ value: string; label: string }>>;
}

export const DynamicList: React.FC<DynamicListProps> = ({
  schema,
  items,
  totalCount,
  page,
  pageSize,
  loading,
  error,
  searchTerm = '',
  filterValues = {},
  sortBy,
  sortDirection = 'asc',
  onSearchChange,
  onFilterChange,
  onSortChange,
  onPageChange,
  onPageSizeChange,
  onRefresh,
  onAction,
  lookupOptionsByFilter = {},
}) => {
  const auth = useContext(AuthContext);
  const [isMobileViewport, setIsMobileViewport] = useState<boolean>(() =>
    typeof window !== 'undefined' && typeof window.matchMedia === 'function'
      ? window.matchMedia('(max-width: 767px)').matches
      : false
  );

  useEffect(() => {
    if (typeof window === 'undefined' || typeof window.matchMedia !== 'function') return;
    const mq = window.matchMedia('(max-width: 767px)');
    const onChange = (e: MediaQueryListEvent) => setIsMobileViewport(e.matches);
    setIsMobileViewport(mq.matches);
    if (typeof mq.addEventListener === 'function') {
      mq.addEventListener('change', onChange);
      return () => mq.removeEventListener('change', onChange);
    }
    return undefined;
  }, []);

  let activeFacility: { timezone?: string | null; countryCode?: string | null } | null = null;
  try {
    // Allow isolated unit tests without FacilityProvider to render cleanly
    // eslint-disable-next-line react-hooks/rules-of-hooks
    activeFacility = useFacility()?.activeFacility ?? null;
  } catch {
    activeFacility = null;
  }

  const formatterCtx: FormatterContext = {
    timeZone: activeFacility?.timezone ?? undefined,
    countryCode: activeFacility?.countryCode ?? undefined,
    showDualBsDate: activeFacility?.countryCode?.toUpperCase() === 'NP',
  };

  const checkPermission = (perm?: string, alternates?: string[]): boolean => {
    if (!perm && (!alternates || alternates.length === 0)) return true;
    if (!auth || !auth.user) return false;
    if (perm && auth.hasPermission(perm)) return true;
    if (alternates && alternates.some((alt) => auth.hasPermission(alt))) return true;
    return false;
  };

  const isActionPermitted = (action: ActionDefinition): boolean => {
    if (action.superAdminOnly && !auth?.isSuperAdmin) return false;
    if (action.allowedUserTypes && action.allowedUserTypes.length > 0) {
      const uType = String(auth?.user?.userType ?? '');
      if (!action.allowedUserTypes.some((ut) => ut.toLowerCase() === uType.toLowerCase())) {
        return false;
      }
    }
    return checkPermission(action.permission, action.alternatePermissions);
  };

  const fieldMap = new Map(schema.fields.map((f) => [f.name, f]));

  const effectiveColumns = (schema.views.list.columns || []).filter((col) => {
    const fieldDef = fieldMap.get(col.field);
    if (fieldDef?.hidden) return false;
    if (fieldDef?.readPermission && !checkPermission(fieldDef.readPermission)) return false;
    return true;
  });

  const headerActions = schema.actions.filter(
    (a) => a.target === 'header' && isActionPermitted(a)
  );

  const rowActions = schema.actions.filter(
    (a) => a.target === 'row' && isActionPermitted(a)
  );

  const visibleFilters: SchemaFilterDefinition[] = (schema.filters || []).filter((fl) => {
    if (fl.fieldRef) {
      const f = fieldMap.get(fl.fieldRef);
      if (!f || f.hidden) return false;
      if (f.readPermission && !checkPermission(f.readPermission)) return false;
    }
    return true;
  });

  const totalPages = Math.max(1, Math.ceil(totalCount / pageSize));
  const allowedPageSizes = schema.allowedPageSizes && schema.allowedPageSizes.length > 0
    ? schema.allowedPageSizes
    : [10, 20, 50];

  const getRowKey = (item: any, index: number): string => {
    const raw = item?.[schema.primaryKey];
    if (raw !== undefined && raw !== null && raw !== '') {
      return String(raw);
    }
    return `row-idx-${page}-${index}`;
  };

  const renderCellContent = (item: any, col: ListColumnDefinition) => {
    const rawVal = item[col.field];
    const fieldDef = fieldMap.get(col.field);

    if (rawVal === undefined || rawVal === null || rawVal === '') {
      return <span className="cell-muted">—</span>;
    }

    const format = col.format || fieldDef?.type || 'text';

    switch (format) {
      case 'code':
        return <span className="code-badge">{String(rawVal)}</span>;

      case 'badge': {
        const option = fieldDef?.options?.find(
          (opt) => String(opt.value).toLowerCase() === String(rawVal).toLowerCase()
        );
        const label = option?.label || String(rawVal);
        const variant = option?.variant || 'secondary';
        const icon = option?.icon;
        return <StatusBadge label={label} variant={variant} icon={icon} />;
      }

      case 'boolean': {
        const boolVal = rawVal === true || String(rawVal).toLowerCase() === 'true';
        return (
          <StatusBadge
            label={boolVal ? 'Yes' : 'No'}
            variant={boolVal ? 'success' : 'secondary'}
          />
        );
      }

      case 'currency':
        return <span className="currency-pill">{String(rawVal)}</span>;

      case 'uom':
        return <span className="code-badge">{String(rawVal)}</span>;

      case 'date':
        return <span>{formatDate(rawVal, formatterCtx)}</span>;

      case 'datetime':
        return <span>{formatDateTime(rawVal, formatterCtx)}</span>;

      default: {
        if (fieldDef?.unitSuffix && typeof rawVal === 'number') {
          return (
            <span className="tabular-nums">
              {rawVal} {fieldDef.unitSuffix}
            </span>
          );
        }
        return <span>{String(rawVal)}</span>;
      }
    }
  };

  const getVisibleRowActionsForItem = (item: any) =>
    rowActions.filter((a) => evaluateSchemaCondition(a.workflowCondition, item));

  return (
    <div className="dynamic-list-container" role="region" aria-label={`${schema.pluralTitle} Directory`}>
      {/* TOOLBAR */}
      <div className="list-toolbar card">
        <div className="toolbar-left">
          <div className="search-box">
            <AppIcon name="Search" size="sm" color="muted" className="search-icon" />
            <input
              type="text"
              className="search-input"
              placeholder={`Search ${schema.pluralTitle.toLowerCase()}...`}
              value={searchTerm}
              onChange={(e) => onSearchChange(e.target.value)}
              aria-label={`Search ${schema.pluralTitle}`}
              data-testid="search-input"
            />
            {searchTerm && (
              <button
                type="button"
                className="clear-search-btn"
                onClick={() => onSearchChange('')}
                aria-label="Clear search"
              >
                <AppIcon name="X" size="xs" />
              </button>
            )}
          </div>

          {visibleFilters.map((fl) => {
            const opts =
              fl.type === 'lookup'
                ? lookupOptionsByFilter[fl.queryParam] || []
                : (fl.options || []).map((o) => ({ value: String(o.value), label: o.label }));
            return (
              <div key={fl.name} className="filter-select-wrap">
                <label htmlFor={`filter-${fl.name}`} className="sr-only">
                  {fl.label}
                </label>
                <select
                  id={`filter-${fl.name}`}
                  className="filter-select"
                  aria-label={`Filter by ${fl.label}`}
                  value={filterValues[fl.queryParam] ?? ''}
                  onChange={(e) => onFilterChange?.(fl.queryParam, e.target.value)}
                  data-testid={`filter-${fl.name}`}
                >
                  <option value="">All {fl.label}</option>
                  {opts.map((o) => (
                    <option key={o.value} value={o.value}>
                      {o.label}
                    </option>
                  ))}
                </select>
              </div>
            );
          })}
        </div>

        <div className="toolbar-right">
          {schema.effectiveEndpoint && (
            <button
              type="button"
              className="btn btn-outline"
              onClick={() => onAction('inspect-effective')}
              data-testid="action-inspect-effective"
            >
              <AppIcon name="Eye" size="sm" />
              <span>Effective Policy</span>
            </button>
          )}

          <button
            type="button"
            className="btn btn-secondary btn-icon"
            onClick={onRefresh}
            title="Refresh list"
            aria-label="Refresh list"
            data-testid="refresh-btn"
          >
            <AppIcon name="RefreshCw" size="sm" />
            <span className="btn-text">Refresh</span>
          </button>

          {headerActions.map((action) => (
            <button
              key={action.id}
              type="button"
              className={`btn btn-${action.variant || 'primary'}`}
              onClick={() => onAction(action.id)}
              data-testid={`action-${action.id}`}
            >
              {action.icon && <AppIcon name={action.icon} size="sm" />}
              <span>{action.label}</span>
            </button>
          ))}
        </div>
      </div>

      {error && (
        <div className="alert-notice alert-danger" role="alert">
          <AppIcon name="AlertCircle" size="sm" color="danger" />
          <span>{error}</span>
        </div>
      )}

      {/* TABLE & RESPONSIVE CARD CONTAINER */}
      <div className="card table-card">
        {loading ? (
          <div className="table-loading-skeleton" role="status" aria-live="polite">
            <AppIcon name="RefreshCw" size="md" color="primary" className="spin-icon" />
            <span>Loading {schema.pluralTitle.toLowerCase()}...</span>
          </div>
        ) : items.length === 0 ? (
          <div className="empty-state-card" data-testid="empty-state">
            <div className="empty-icon-wrap">
              <AppIcon
                name={schema.views.list.emptyState?.icon || schema.icon || 'Boxes'}
                size="xl"
                color="muted"
              />
            </div>
            <h3 className="empty-title">
              {schema.views.list.emptyState?.title || `No ${schema.pluralTitle} Found`}
            </h3>
            <p className="empty-desc">
              {schema.views.list.emptyState?.description ||
                `There are no ${schema.pluralTitle.toLowerCase()} recorded in this scope.`}
            </p>
            {headerActions.length > 0 && schema.views.list.emptyState?.actionLabel && (
              <button
                type="button"
                className="btn btn-primary"
                onClick={() => onAction(headerActions[0].id)}
              >
                <AppIcon name={headerActions[0].icon || 'Plus'} size="sm" />
                <span>{schema.views.list.emptyState.actionLabel}</span>
              </button>
            )}
          </div>
        ) : (
          <>
            {/* DESKTOP / TABLET TABLE VIEW */}
            {!isMobileViewport ? (
            <div className="table-responsive desktop-table-view">
              <table className="enterprise-data-table" data-testid="entity-table">
                <thead>
                  <tr>
                    {effectiveColumns.map((col) => {
                      const fieldDef = fieldMap.get(col.field);
                      const label = col.label || fieldDef?.label || col.field;
                      const isSorted = sortBy === col.field;
                      const alignClass = col.align ? `text-${col.align}` : '';
                      const priorityClass = col.priority === 'low' ? 'col-priority-low' : '';

                      return (
                        <th
                          key={col.field}
                          style={{ width: col.width }}
                          className={`${alignClass} ${priorityClass}`}
                          aria-sort={
                            isSorted
                              ? sortDirection === 'asc'
                                ? 'ascending'
                                : 'descending'
                              : col.sortable
                                ? 'none'
                                : undefined
                          }
                        >
                          {col.sortable ? (
                            <button
                              type="button"
                              className={`th-sort-btn ${alignClass}`}
                              onClick={() => onSortChange(col.field)}
                              aria-label={`Sort by ${label}`}
                            >
                              <span>{label}</span>
                              <span className="sort-icon-wrap">
                                {isSorted ? (
                                  <AppIcon
                                    name={sortDirection === 'asc' ? 'ChevronUp' : 'ChevronDown'}
                                    size="xs"
                                    color="primary"
                                  />
                                ) : (
                                  <AppIcon name="ArrowUpDown" size="xs" color="muted" />
                                )}
                              </span>
                            </button>
                          ) : (
                            <div className={`th-content ${alignClass}`}>
                              <span>{label}</span>
                            </div>
                          )}
                        </th>
                      );
                    })}
                    {rowActions.length > 0 && <th className="text-right">Actions</th>}
                  </tr>
                </thead>
                <tbody>
                  {items.map((item, idx) => {
                    const keyVal = getRowKey(item, idx);
                    const visibleActions = getVisibleRowActionsForItem(item);

                    return (
                      <tr key={keyVal} data-testid={`row-${keyVal}`}>
                        {effectiveColumns.map((col) => {
                          const alignClass = col.align ? `text-${col.align}` : '';
                          const priorityClass = col.priority === 'low' ? 'col-priority-low' : '';
                          return (
                            <td key={col.field} className={`${alignClass} ${priorityClass}`}>
                              {renderCellContent(item, col)}
                            </td>
                          );
                        })}
                        {rowActions.length > 0 && (
                          <td className="text-right">
                            <div className="row-actions-group">
                              {visibleActions.map((action) => {
                                const disabled = action.disabledWhen
                                  ? evaluateSchemaCondition(action.disabledWhen, item)
                                  : false;
                                return (
                                  <button
                                    key={action.id}
                                    type="button"
                                    className={`btn-row-action btn-row-${action.variant || 'secondary'}`}
                                    onClick={() => onAction(action.id, item)}
                                    disabled={disabled}
                                    title={action.label}
                                    aria-label={`${action.label} ${keyVal}`}
                                    data-testid={`row-action-${action.id}-${keyVal}`}
                                  >
                                    {action.icon && <AppIcon name={action.icon} size="xs" />}
                                    <span className="row-action-text">{action.label}</span>
                                  </button>
                                );
                              })}
                            </div>
                          </td>
                        )}
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
            ) : (
            /* MOBILE CARD STACK (<= 767px) */
            <div className="mobile-cards-view" data-testid="mobile-entity-cards">
              {items.map((item, idx) => {
                const keyVal = getRowKey(item, idx);
                const visibleActions = getVisibleRowActionsForItem(item);
                return (
                  <article key={keyVal} className="mobile-entity-card" data-testid={`mobile-card-${keyVal}`}>
                    <dl className="mobile-card-grid">
                      {effectiveColumns.map((col) => {
                        const fieldDef = fieldMap.get(col.field);
                        const label = col.label || fieldDef?.label || col.field;
                        return (
                          <div key={col.field} className="mobile-card-row">
                            <dt className="mobile-card-label">{label}</dt>
                            <dd className="mobile-card-value">{renderCellContent(item, col)}</dd>
                          </div>
                        );
                      })}
                    </dl>
                    {visibleActions.length > 0 && (
                      <div className="mobile-card-actions">
                        {visibleActions.map((action) => {
                          const disabled = action.disabledWhen
                            ? evaluateSchemaCondition(action.disabledWhen, item)
                            : false;
                          return (
                            <button
                              key={action.id}
                              type="button"
                              className={`btn-row-action btn-row-${action.variant || 'secondary'}`}
                              onClick={() => onAction(action.id, item)}
                              disabled={disabled}
                              data-testid={`mobile-action-${action.id}-${keyVal}`}
                            >
                              {action.icon && <AppIcon name={action.icon} size="xs" />}
                              <span>{action.label}</span>
                            </button>
                          );
                        })}
                      </div>
                    )}
                  </article>
                );
              })}
            </div>
            )}
          </>
        )}

        {/* PAGINATION FOOTER */}
        {!loading && totalCount > 0 && (
          <div className="table-pagination">
            <span className="pagination-info">
              Showing <strong>{(page - 1) * pageSize + 1}</strong> &ndash;{' '}
              <strong>{Math.min(page * pageSize, totalCount)}</strong> of{' '}
              <strong>{totalCount}</strong> records
            </span>

            <div className="pagination-controls">
              {onPageSizeChange && (
                <select
                  className="page-size-select"
                  aria-label="Rows per page"
                  value={pageSize}
                  onChange={(e) => onPageSizeChange(Number(e.target.value))}
                >
                  {allowedPageSizes.map((sz) => (
                    <option key={sz} value={sz}>
                      {sz} / page
                    </option>
                  ))}
                </select>
              )}
              <button
                type="button"
                className="btn-page-nav"
                disabled={page <= 1}
                onClick={() => onPageChange(page - 1)}
                aria-label="Previous page"
              >
                <AppIcon name="ChevronLeft" size="sm" />
                <span>Prev</span>
              </button>
              <span className="page-indicator">
                Page {page} of {totalPages}
              </span>
              <button
                type="button"
                className="btn-page-nav"
                disabled={page >= totalPages}
                onClick={() => onPageChange(page + 1)}
                aria-label="Next page"
              >
                <span>Next</span>
                <AppIcon name="ChevronRight" size="sm" />
              </button>
            </div>
          </div>
        )}
      </div>

      <style>{`
        .dynamic-list-container {
          display: flex;
          flex-direction: column;
          gap: 16px;
          min-width: 0;
        }
        .sr-only {
          position: absolute;
          width: 1px;
          height: 1px;
          padding: 0;
          margin: -1px;
          overflow: hidden;
          clip: rect(0, 0, 0, 0);
          border: 0;
        }
        .list-toolbar {
          display: flex;
          align-items: center;
          justify-content: space-between;
          padding: 16px 20px;
          gap: 12px;
          flex-wrap: wrap;
        }
        .toolbar-left {
          display: flex;
          align-items: center;
          gap: 10px;
          flex: 1;
          min-width: 220px;
          flex-wrap: wrap;
        }
        .toolbar-right {
          display: flex;
          align-items: center;
          gap: 10px;
          flex-wrap: wrap;
        }
        .search-box {
          position: relative;
          display: flex;
          align-items: center;
          width: 100%;
          max-width: 320px;
          min-width: 180px;
        }
        .search-icon {
          position: absolute;
          left: 12px;
          pointer-events: none;
        }
        .search-input {
          width: 100%;
          padding: 9px 34px;
          border-radius: var(--radius-sm);
          border: 1px solid var(--border-actionable);
          font-family: inherit;
          font-size: 13.5px;
          color: var(--text-main);
          background: #ffffff;
          min-height: 40px;
        }
        .search-input:focus {
          outline: none;
          border-color: var(--brand-primary);
          box-shadow: 0 0 0 3px rgba(82, 84, 230, 0.15);
        }
        .filter-select {
          min-height: 40px;
          padding: 8px 12px;
          border-radius: var(--radius-sm);
          border: 1px solid var(--border-actionable);
          background: #ffffff;
          color: var(--text-main);
          font-size: 13px;
        }
        .clear-search-btn {
          position: absolute;
          right: 10px;
          color: var(--text-muted);
          padding: 2px;
        }
        .table-card {
          padding: 0;
          overflow: hidden;
        }
        .table-responsive {
          width: 100%;
          overflow-x: auto;
        }
        .enterprise-data-table {
          width: 100%;
          border-collapse: collapse;
          text-align: left;
          font-size: 13.5px;
        }
        .enterprise-data-table th {
          background: #f8fafc;
          padding: 12px 16px;
          font-size: 11.5px;
          font-weight: 700;
          color: var(--text-muted);
          text-transform: uppercase;
          letter-spacing: 0.05em;
          border-bottom: 1px solid var(--border-subtle);
          user-select: none;
        }
        .th-sort-btn {
          display: inline-flex;
          align-items: center;
          gap: 6px;
          font: inherit;
          text-transform: inherit;
          letter-spacing: inherit;
          color: inherit;
          padding: 2px 4px;
          border-radius: var(--radius-xs);
          width: 100%;
        }
        .th-sort-btn.text-right { justify-content: flex-end; }
        .th-sort-btn.text-center { justify-content: center; }
        .th-sort-btn:hover { color: var(--brand-primary); }
        .th-content { display: inline-flex; align-items: center; gap: 6px; }
        .sort-icon-wrap { display: inline-flex; }
        .enterprise-data-table td {
          padding: 13px 16px;
          border-bottom: 1px solid var(--border-subtle);
          color: var(--text-main);
          vertical-align: middle;
        }
        .enterprise-data-table tbody tr:hover { background: #fafbfc; }
        .text-center { text-align: center; }
        .text-right { text-align: right; }
        .tabular-nums { font-variant-numeric: tabular-nums; }
        .code-badge {
          display: inline-block;
          font-family: 'JetBrains Mono', 'SF Mono', Consolas, monospace;
          font-weight: 700;
          font-size: 12.5px;
          padding: 2px 7px;
          background: #f1f5f9;
          border-radius: var(--radius-xs);
          color: var(--brand-navy-900);
          border: 1px solid #e2e8f0;
        }
        .currency-pill {
          display: inline-block;
          font-family: monospace;
          font-weight: 700;
          font-size: 12px;
          padding: 2px 8px;
          background: #eef2ff;
          color: #4338ca;
          border-radius: var(--radius-xs);
        }
        .cell-muted { color: var(--text-muted); }
        .row-actions-group {
          display: flex;
          align-items: center;
          justify-content: flex-end;
          gap: 6px;
          flex-wrap: wrap;
        }
        .btn-row-action {
          display: inline-flex;
          align-items: center;
          gap: 4px;
          padding: 6px 10px;
          min-height: 32px;
          border-radius: var(--radius-xs);
          font-size: 12px;
          font-weight: 600;
          border: 1px solid transparent;
        }
        .btn-row-secondary { background: #ffffff; border-color: #cbd5e1; color: var(--text-main); }
        .btn-row-secondary:hover { background: #f1f5f9; border-color: var(--brand-primary); }
        .btn-row-outline { background: transparent; border-color: var(--brand-primary); color: var(--brand-primary); }
        .btn-row-primary { background: var(--brand-primary); color: #ffffff; }
        .btn-row-danger { background: #fffafa; border-color: #fca5a5; color: var(--status-danger-text); }
        .btn-row-danger:hover { background: var(--status-danger-bg); border-color: var(--status-danger-border); }
        .mobile-cards-view {
          display: none;
          flex-direction: column;
          gap: 12px;
          padding: 12px;
        }
        .mobile-entity-card {
          border: 1px solid var(--border-subtle);
          border-radius: var(--radius-sm);
          padding: 14px;
          background: #ffffff;
          display: flex;
          flex-direction: column;
          gap: 12px;
        }
        .mobile-card-grid {
          display: flex;
          flex-direction: column;
          gap: 8px;
          margin: 0;
        }
        .mobile-card-row {
          display: flex;
          justify-content: space-between;
          align-items: center;
          gap: 12px;
          border-bottom: 1px dashed #e2e8f0;
          padding-bottom: 6px;
        }
        .mobile-card-label {
          font-size: 12px;
          font-weight: 650;
          color: var(--text-muted);
        }
        .mobile-card-value {
          margin: 0;
          font-size: 13px;
          text-align: right;
          word-break: break-word;
        }
        .mobile-card-actions {
          display: flex;
          flex-wrap: wrap;
          gap: 8px;
          justify-content: flex-end;
        }
        .table-loading-skeleton {
          display: flex;
          align-items: center;
          justify-content: center;
          gap: 12px;
          padding: 48px 24px;
          color: var(--text-muted);
          font-size: 14px;
        }
        .spin-icon { animation: spin 1s linear infinite; }
        @keyframes spin { from { transform: rotate(0deg); } to { transform: rotate(360deg); } }
        .empty-state-card {
          display: flex;
          flex-direction: column;
          align-items: center;
          justify-content: center;
          padding: 56px 24px;
          text-align: center;
        }
        .empty-icon-wrap {
          width: 64px;
          height: 64px;
          border-radius: var(--radius-full);
          background: #f1f5f9;
          display: flex;
          align-items: center;
          justify-content: center;
          margin-bottom: 16px;
        }
        .empty-title { font-size: 17px; font-weight: 750; color: var(--text-main); margin-bottom: 6px; }
        .empty-desc { font-size: 13.5px; color: var(--text-muted); max-width: 440px; margin-bottom: 20px; }
        .table-pagination {
          display: flex;
          align-items: center;
          justify-content: space-between;
          padding: 14px 20px;
          background: #f8fafc;
          border-top: 1px solid var(--border-subtle);
          font-size: 13px;
          color: var(--text-muted);
          flex-wrap: wrap;
          gap: 12px;
        }
        .pagination-controls { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }
        .page-size-select {
          padding: 5px 8px;
          border-radius: var(--radius-xs);
          border: 1px solid #cbd5e1;
          background: #ffffff;
          font-size: 12.5px;
        }
        .btn-page-nav {
          display: inline-flex;
          align-items: center;
          gap: 4px;
          padding: 5px 10px;
          background: #ffffff;
          border: 1px solid #cbd5e1;
          border-radius: var(--radius-xs);
          color: var(--text-main);
          font-size: 12.5px;
          font-weight: 600;
        }
        .btn-page-nav:disabled { opacity: 0.5; cursor: not-allowed; }
        .page-indicator { font-weight: 600; }
        @media (max-width: 900px) {
          .col-priority-low { display: none; }
        }
        @media (max-width: 767px) {
          .desktop-table-view { display: none; }
          .mobile-cards-view { display: flex; }
          .search-box { max-width: 100%; }
          .table-pagination { flex-direction: column; align-items: stretch; text-align: center; }
          .pagination-controls { justify-content: center; }
        }
      `}</style>
    </div>
  );
};
