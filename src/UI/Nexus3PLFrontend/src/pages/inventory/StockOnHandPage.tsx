import React, { useState, useEffect, useCallback } from 'react';
import { useFacility } from '../../context/FacilityContext';
import { useAuth } from '../../context/AuthContext';
import { AppIcon } from '../../components/common/AppIcon';
import { inventoryApi } from '../../services/inventoryApi';
import { StockOnHandDto, StockOnHandQuery } from '../../types/inventory';
import { formatNumber } from '../../utils/formatters';
import '../../styles/warehouse-ops.css';

export const StockOnHandPage: React.FC = () => {
  const { activeFacility } = useFacility();
  const { user } = useAuth();

  const [stockItems, setStockItems] = useState<StockOnHandDto[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  // Filters
  const [searchSku, setSearchSku] = useState('');
  const [page, setPage] = useState(1);
  const pageSize = 15;

  const loadStock = useCallback(
    async (signal?: AbortSignal) => {
      if (!activeFacility) return;
      try {
        setLoading(true);
        setError(null);
        const query: StockOnHandQuery = {
          facilityId: activeFacility.id,
          searchSku: searchSku.trim() || undefined,
          pageNumber: page,
          pageSize,
        };
        const res = await inventoryApi.getStockOnHand(query, signal);
        setStockItems(res.items);
        setTotalCount(res.totalCount);
      } catch (err: any) {
        if (err.name !== 'AbortError') {
          setError(err.message || 'Failed to query stock on hand ledger');
        }
      } finally {
        setLoading(false);
      }
    },
    [activeFacility, searchSku, page]
  );

  useEffect(() => {
    const ctrl = new AbortController();
    loadStock(ctrl.signal);
    return () => ctrl.abort();
  }, [loadStock]);

  // Aggregate metrics
  const totalAvailable = stockItems.reduce((acc, s) => acc + (s.qtyAvailable || 0), 0);
  const totalQuarantinedOrDamaged = stockItems.reduce(
    (acc, s) => acc + (s.qtyQuarantined || 0) + (s.qtyDamaged || 0),
    0
  );
  const totalAllocated = stockItems.reduce((acc, s) => acc + (s.qtyAllocated || 0) + (s.qtyReserved || 0), 0);
  const totalPages = Math.max(1, Math.ceil(totalCount / pageSize));

  const isStagingLocation = (code: string) => {
    return code.toUpperCase().includes('STAGING') || code.toUpperCase().includes('STG');
  };

  return (
    <div className="stock-page-container" role="region" aria-label="Stock On Hand Ledger">
      <div className="ops-page-header">
        <div className="ops-page-header-text">
          <div className="ops-header-icon-title">
            <span className="ops-header-icon-pill" aria-hidden="true">
              <AppIcon name="Boxes" size="md" color="primary" />
            </span>
            <h2 className="ops-page-title">Stock on Hand &amp; Inventory Ledger</h2>
          </div>
          <p className="ops-page-subtitle">
            Real-Time Location Balances &bull; {activeFacility ? `${activeFacility.name} (${activeFacility.facilityCode})` : 'All Facilities'}
            {user?.companyName ? ` • Tenant: ${user.companyName}` : ''}
          </p>
        </div>
        <div className="ops-header-actions">
          <button
            type="button"
            className="btn btn-secondary"
            onClick={() => void loadStock()}
            disabled={loading}
            data-testid="refresh-stock-btn"
          >
            <AppIcon name="RefreshCw" size="sm" />
            <span>Refresh</span>
          </button>
        </div>
      </div>

      {error && (
        <div className="alert-banner error" role="alert">
          <div className="alert-content">
            <AppIcon name="AlertTriangle" size="sm" color="danger" />
            <span>{error}</span>
          </div>
        </div>
      )}

      {/* UNIFIED 4-COLUMN CONCEPT D KPI BAND */}
      <div className="ops-kpi-band">
        <div className="ops-kpi-cell">
          <span className="ops-kpi-label">SKU records</span>
          <span className="ops-kpi-value" data-testid="metric-total-skus">{totalCount}</span>
          <span className="ops-kpi-sub">Active ledger lines</span>
        </div>
        <div className="ops-kpi-cell">
          <span className="ops-kpi-label">Available for order</span>
          <span className="ops-kpi-value text-success" data-testid="metric-available-qty">
            {formatNumber(totalAvailable, { countryCode: activeFacility?.countryCode })}
          </span>
          <span className="ops-kpi-sub">Unreserved stock</span>
        </div>
        <div className="ops-kpi-cell">
          <span className="ops-kpi-label">Allocated / reserved</span>
          <span className="ops-kpi-value text-warning">
            {formatNumber(totalAllocated, { countryCode: activeFacility?.countryCode })}
          </span>
          <span className="ops-kpi-sub">Waves &amp; holds</span>
        </div>
        <div className="ops-kpi-cell">
          <span className="ops-kpi-label">Quarantine / damaged</span>
          <span className="ops-kpi-value text-danger" data-testid="metric-quarantine-qty">
            {formatNumber(totalQuarantinedOrDamaged, { countryCode: activeFacility?.countryCode })}
          </span>
          <span className="ops-kpi-sub">QC hold &amp; damage</span>
        </div>
      </div>

      {/* SEARCH BAR */}
      <div className="filter-bar card">
        <div className="filter-group">
          <label htmlFor="stock-search-input" className="sr-only">
            Search inventory by SKU, description, or location
          </label>
          <div className="ops-search-wrap">
            <span className="ops-search-icon" aria-hidden="true">
              <AppIcon name="Search" size="sm" color="muted" />
            </span>
            <input
              id="stock-search-input"
              type="text"
              className="form-input search-input"
              placeholder="Search by SKU, description, or location code..."
              aria-label="Search inventory by SKU, description, or location"
              value={searchSku}
              onChange={(e) => {
                setSearchSku(e.target.value);
                setPage(1);
              }}
              data-testid="search-stock-input"
            />
            {searchSku && (
              <button
                type="button"
                className="ops-search-clear"
                onClick={() => {
                  setSearchSku('');
                  setPage(1);
                }}
                aria-label="Clear search"
              >
                <AppIcon name="X" size="xs" />
              </button>
            )}
          </div>
        </div>
      </div>

      {/* STOCK TABLE (VQA-003 & VQA-013) */}
      <div className="card table-card">
        {loading ? (
          <div className="table-loading" role="status" data-testid="stock-loading">
            <AppIcon name="RefreshCw" size="sm" className="spin-icon" />
            <span>Loading real-time stock balances...</span>
          </div>
        ) : (
          <>
            <div
              className="table-responsive"
              tabIndex={0}
              role="region"
              aria-label="Stock on hand ledger table"
            >
              <table className="enterprise-table" data-testid="stock-table">
                <thead>
                  <tr>
                    <th>SKU</th>
                    <th>Description</th>
                    <th>Location</th>
                    <th>Barcode</th>
                    <th>Lot #</th>
                    <th className="num-col">Available</th>
                    <th className="num-col">Allocated</th>
                    <th className="num-col">Quarantine</th>
                    <th className="num-col">Damaged</th>
                    <th className="num-col">Total</th>
                  </tr>
                </thead>
                <tbody>
                  {stockItems.length === 0 ? (
                    <tr>
                      <td colSpan={10} className="empty-row" data-testid="empty-stock-row">
                        No stock-on-hand records found for this facility and tenant.
                      </td>
                    </tr>
                  ) : (
                    stockItems.map((item) => (
                      <tr key={item.id} data-testid={`stock-row-${item.id}`}>
                        <td className="fw-600 code-font">{item.sku}</td>
                        <td>{item.itemDescription || '—'}</td>
                        <td>
                          <div className="location-cell">
                            <span className="code-font fw-600">{item.locationCode}</span>
                            {isStagingLocation(item.locationCode) ? (
                              <span className="loc-badge staging">Staging</span>
                            ) : (
                              <span className="loc-badge storage">Bin</span>
                            )}
                          </div>
                        </td>
                        <td className="code-font">{item.locationBarcode}</td>
                        <td>{item.lotNumber ? <span className="code-font">{item.lotNumber}</span> : '—'}</td>
                        <td className="num-col fw-600 text-success">{item.qtyAvailable}</td>
                        <td className="num-col">{item.qtyAllocated + item.qtyReserved}</td>
                        <td className={`num-col ${item.qtyQuarantined > 0 ? 'text-warning fw-600' : ''}`}>
                          {item.qtyQuarantined}
                        </td>
                        <td className={`num-col ${item.qtyDamaged > 0 ? 'text-danger fw-600' : ''}`}>
                          {item.qtyDamaged}
                        </td>
                        <td className="num-col fw-700">{item.totalQuantity}</td>
                      </tr>
                    ))
                  )}
                </tbody>
              </table>
            </div>

            {totalCount > pageSize && (
              <div className="ops-pagination">
                <span>
                  Showing <strong>{(page - 1) * pageSize + 1}</strong> &ndash;{' '}
                  <strong>{Math.min(page * pageSize, totalCount)}</strong> of{' '}
                  <strong>{totalCount}</strong> records
                </span>
                <div className="ops-pagination-actions">
                  <button
                    type="button"
                    className="btn btn-secondary btn-sm"
                    disabled={page <= 1}
                    onClick={() => setPage((p) => Math.max(1, p - 1))}
                  >
                    Previous
                  </button>
                  <span>Page {page} of {totalPages}</span>
                  <button
                    type="button"
                    className="btn btn-secondary btn-sm"
                    disabled={page >= totalPages}
                    onClick={() => setPage((p) => Math.min(totalPages, p + 1))}
                  >
                    Next
                  </button>
                </div>
              </div>
            )}
          </>
        )}
      </div>
    </div>
  );
};
