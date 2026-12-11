import React from 'react';
import { AppIcon } from '../common/AppIcon';
import { formatCurrency, formatNumber } from '../../utils/formatters';
import type { CurrencyValuationPartitionDto } from '../../services/inventoryIntelligenceApi';

export interface CurrencyPartitionCardProps {
  title?: string;
  partitions: CurrencyValuationPartitionDto[];
  isMixedCurrency: boolean;
  valuationStatus?: string;
  costUnavailableSkuCount?: number;
  countryCode?: string | null;
  testId?: string;
}

export const CurrencyPartitionCard: React.FC<CurrencyPartitionCardProps> = ({
  title = 'Valuation by Currency',
  partitions,
  isMixedCurrency,
  valuationStatus,
  costUnavailableSkuCount = 0,
  countryCode,
  testId = 'currency-partition-card',
}) => {
  if (!partitions || partitions.length === 0) {
    return (
      <div className="analytics-panel" data-testid={testId}>
        <div className="analytics-panel-header">
          <h3>{title}</h3>
        </div>
        <div className="analytics-notice warning">
          <AppIcon name="AlertTriangle" size={16} />
          <span>No priced inventory records are available for the selected scope.</span>
        </div>
      </div>
    );
  }

  return (
    <div className="analytics-panel" data-testid={testId}>
      <div className="analytics-panel-header">
        <div>
          <h3>{title}</h3>
          <div className="analytics-panel-subtitle">
            {isMixedCurrency
              ? 'Mixed currencies detected — totals are strictly partitioned by currency and never combined.'
              : 'Authoritative currency-scoped valuation without fabricated unit-cost fallbacks.'}
          </div>
        </div>
        {valuationStatus && (
          <span className={`freshness-badge ${isMixedCurrency || costUnavailableSkuCount > 0 ? 'stale' : 'fresh'}`}>
            {valuationStatus}
          </span>
        )}
      </div>

      {isMixedCurrency && (
        <div className="analytics-notice warning" role="status">
          <AppIcon name="AlertTriangle" size={16} />
          <span>
            Multiple currencies exist in this facility scope. Select a specific client or review each currency partition below; cross-currency totals are intentionally withheld.
          </span>
        </div>
      )}

      {costUnavailableSkuCount > 0 && (
        <div className="analytics-notice warning" role="status">
          <AppIcon name="AlertCircle" size={16} />
          <span>
            {costUnavailableSkuCount} SKU(s) lack authoritative unit costs. Physical unit counts are preserved, and unpriced items are marked <strong>CostUnavailable</strong> rather than fabricated.
          </span>
        </div>
      )}

      <div className="currency-partition-grid">
        {partitions.map((p) => (
          <div key={p.currency} className="currency-partition-item" data-testid={`currency-partition-${p.currency}`}>
            <div className="currency-partition-code">
              <span>{p.currency}</span>
              <span className="analytics-panel-subtitle">{p.skuCount} SKUs</span>
            </div>
            <div className="currency-partition-amount">
              {p.totalInventoryValue !== null && p.totalInventoryValue !== undefined
                ? formatCurrency(p.totalInventoryValue, p.currency, { countryCode: countryCode ?? undefined })
                : 'Cost Unavailable'}
            </div>
            <div className="currency-partition-meta">
              {formatNumber(p.totalUnits)} units
              {p.deadStockValue !== null && p.deadStockValue !== undefined && p.deadStockValue > 0
                ? ` • Dead stock: ${formatCurrency(p.deadStockValue, p.currency, { countryCode: countryCode ?? undefined })}`
                : ''}
              {p.costUnavailableSkuCount > 0 ? ` • ${p.costUnavailableSkuCount} unpriced` : ''}
            </div>
          </div>
        ))}
      </div>
    </div>
  );
};
