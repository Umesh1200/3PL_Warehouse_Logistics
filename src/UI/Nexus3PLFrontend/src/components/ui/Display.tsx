import React, { useState } from 'react';
import { AlertCircle, AlertTriangle, CheckCircle2, ChevronDown, ChevronRight, Info } from 'lucide-react';
import { Button } from './Button';

export type Tone = 'neutral' | 'success' | 'warning' | 'danger' | 'info';

export const Badge: React.FC<{ tone?: Tone; dot?: boolean; children: React.ReactNode; className?: string }> = ({
  tone = 'neutral', dot = false, children, className = '',
}) => (
  <span className={`ui-badge ui-badge-${tone} ${className}`.trim()}>
    {dot && <span className="ui-badge-dot" aria-hidden="true" />}
    {children}
  </span>
);

export const StatusBadge: React.FC<{ status: string }> = ({ status }) => {
  const s = status.toLowerCase();
  const tone: Tone =
    ['available', 'active', 'completed', 'normal', 'healthy'].some((k) => s.includes(k)) ? 'success'
      : ['expiring', 'low', 'warning', 'stale', 'partial', 'in progress', 'attention'].some((k) => s.includes(k)) ? 'warning'
        : ['quarantine', 'damaged', 'error', 'critical', 'inactive', 'failed', 'over'].some((k) => s.includes(k)) ? 'danger'
          : ['transit', 'open', 'info', 'zero'].some((k) => s.includes(k)) ? 'info'
            : 'neutral';
  return <Badge tone={tone} dot>{status}</Badge>;
};

export const Avatar: React.FC<{ initials: string; label?: string }> = ({ initials, label }) => (
  <span className="ui-avatar" role="img" aria-label={label || initials}>{initials.slice(0, 2).toUpperCase()}</span>
);

export const Divider: React.FC = () => <hr className="ui-divider" />;
export const Spinner: React.FC<{ label?: string }> = ({ label = 'Loading' }) => (
  <span className="ui-spinner" role="status" aria-label={label} />
);
export const Skeleton: React.FC<{ width?: string | number; height?: string | number }> = ({ width = '100%', height = 16 }) => (
  <div className="ui-skeleton" style={{ width, height }} aria-hidden="true" />
);

export const Alert: React.FC<{ tone?: Exclude<Tone, 'neutral'>; title?: string; children: React.ReactNode }> = ({
  tone = 'info', title, children,
}) => {
  const Icon = tone === 'success' ? CheckCircle2 : tone === 'warning' ? AlertTriangle : tone === 'danger' ? AlertCircle : Info;
  return (
    <div className={`ui-alert ui-alert-${tone}`} role={tone === 'danger' ? 'alert' : 'status'}>
      <Icon size={16} aria-hidden="true" style={{ flexShrink: 0, marginTop: 1 }} />
      <div>
        {title && <strong style={{ display: 'block', marginBottom: 2 }}>{title}</strong>}
        {children}
      </div>
    </div>
  );
};

export const EmptyState: React.FC<{ title: string; description?: string; action?: React.ReactNode }> = ({ title, description, action }) => (
  <div className="ui-state">
    <strong style={{ color: 'var(--ds-text-primary)' }}>{title}</strong>
    {description && <span style={{ maxWidth: 420 }}>{description}</span>}
    {action}
  </div>
);

export const ErrorState: React.FC<{ title?: string; message: string; onRetry?: () => void }> = ({
  title = 'Unable to load data', message, onRetry,
}) => (
  <div className="ui-state" role="alert">
    <AlertCircle size={20} style={{ color: 'var(--ds-status-danger-text)' }} aria-hidden="true" />
    <strong style={{ color: 'var(--ds-text-primary)' }}>{title}</strong>
    <span style={{ maxWidth: 420 }}>{message}</span>
    {onRetry && <Button variant="secondary" size="sm" onClick={onRetry}>Retry</Button>}
  </div>
);

export const LoadingState: React.FC<{ label?: string }> = ({ label = 'Loading…' }) => (
  <div className="ui-state" role="status" aria-live="polite">
    <Spinner label={label} />
    <span>{label}</span>
  </div>
);

export const Card: React.FC<{ children: React.ReactNode; className?: string }> = ({ children, className = '' }) => (
  <div className={`ui-card ${className}`.trim()}>{children}</div>
);

export const Section: React.FC<{ title: string; subtitle?: string; actions?: React.ReactNode; children: React.ReactNode }> = ({
  title, subtitle, actions, children,
}) => (
  <section className="ui-card">
    <div className="ui-page-head" style={{ marginBottom: 12 }}>
      <div>
        <h2 className="ui-section-title">{title}</h2>
        {subtitle && <span className="ui-hint">{subtitle}</span>}
      </div>
      {actions}
    </div>
    {children}
  </section>
);

export const PageHeader: React.FC<{ title: string; subtitle?: string; actions?: React.ReactNode }> = ({ title, subtitle, actions }) => (
  <header className="ui-page-head">
    <div>
      <h1 className="ui-page-title">{title}</h1>
      {subtitle && <p className="ui-hint" style={{ marginTop: 2 }}>{subtitle}</p>}
    </div>
    {actions}
  </header>
);

export const Breadcrumb: React.FC<{ items: string[] }> = ({ items }) => (
  <nav aria-label="Breadcrumb" className="ui-breadcrumb">
    {items.map((item, idx) => (
      <React.Fragment key={item}>
        {idx > 0 && <ChevronRight size={12} aria-hidden="true" />}
        <span aria-current={idx === items.length - 1 ? 'page' : undefined}>{item}</span>
      </React.Fragment>
    ))}
  </nav>
);

export const Pagination: React.FC<{ page: number; totalPages: number; totalItems: number; onPageChange: (p: number) => void }> = ({
  page, totalPages, totalItems, onPageChange,
}) => (
  <div className="ui-pagination">
    <span className="ds-tabular">Page {page} of {Math.max(1, totalPages)} ({totalItems} records)</span>
    <div style={{ display: 'flex', gap: 6 }}>
      <Button size="sm" variant="secondary" disabled={page <= 1} onClick={() => onPageChange(page - 1)}>Previous</Button>
      <Button size="sm" variant="secondary" disabled={page >= totalPages} onClick={() => onPageChange(page + 1)}>Next</Button>
    </div>
  </div>
);

export interface TabItem { id: string; label: string; }
export const Tabs: React.FC<{ items: TabItem[]; activeId: string; onChange: (id: string) => void; 'aria-label'?: string }> = ({
  items, activeId, onChange, 'aria-label': ariaLabel = 'Tabs',
}) => (
  <div role="tablist" aria-label={ariaLabel} className="ui-tabs">
    {items.map((t) => (
      <button
        key={t.id}
        type="button"
        role="tab"
        aria-selected={activeId === t.id}
        className="ui-tab"
        onClick={() => onChange(t.id)}
      >
        {t.label}
      </button>
    ))}
  </div>
);

export const SegmentedControl: React.FC<{ items: TabItem[]; value: string; onChange: (id: string) => void; 'aria-label'?: string }> = ({
  items, value, onChange, 'aria-label': ariaLabel = 'Options',
}) => (
  <div role="group" aria-label={ariaLabel} className="ui-seg">
    {items.map((t) => (
      <button key={t.id} type="button" aria-pressed={value === t.id} className="ui-seg-btn" onClick={() => onChange(t.id)}>
        {t.label}
      </button>
    ))}
  </div>
);

export const Collapsible: React.FC<{ title: string; defaultOpen?: boolean; children: React.ReactNode }> = ({
  title, defaultOpen = false, children,
}) => {
  const [open, setOpen] = useState(defaultOpen);
  return (
    <div className="ui-acc-item">
      <button type="button" className="ui-acc-trigger" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
        <span>{title}</span>
        {open ? <ChevronDown size={14} aria-hidden="true" /> : <ChevronRight size={14} aria-hidden="true" />}
      </button>
      {open && <div className="ui-acc-panel">{children}</div>}
    </div>
  );
};

export const Accordion: React.FC<{ items: Array<{ id: string; title: string; content: React.ReactNode }> }> = ({ items }) => (
  <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
    {items.map((it) => <Collapsible key={it.id} title={it.title}>{it.content}</Collapsible>)}
  </div>
);
