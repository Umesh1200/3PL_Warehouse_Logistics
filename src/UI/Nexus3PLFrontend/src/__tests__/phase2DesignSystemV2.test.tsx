import React from 'react';
import { describe, it, expect, vi, beforeAll } from 'vitest';
import { render, screen, fireEvent } from '@testing-library/react';
import { cn } from '../lib/cn';
import { Alert, BrandLogo, Button, ForbiddenState, NativeSelect } from '../components/ui';
import { StatusBadge as LegacyStatusBadge } from '../components/common/StatusBadge';
import { KpiStatCard } from '../components/ui/KpiStatCard';

beforeAll(() => {
  // Recharts ResponsiveContainer uses ResizeObserver in browser environments.
  if (typeof globalThis.ResizeObserver === 'undefined') {
    globalThis.ResizeObserver = class {
      observe() {}
      unobserve() {}
      disconnect() {}
    };
  }
});

describe('Phase 2 Design System v2', () => {
  it('cn() merges conditional classes and resolves Tailwind conflicts', () => {
    expect(cn('px-2 py-1 text-sm', false && 'hidden', 'px-4')).toBe('py-1 text-sm px-4');
  });

  it('BrandLogo renders light, dark, and iconOnly variants cleanly', () => {
    const { rerender } = render(<BrandLogo variant="dark" subtitle="ENTERPRISE WMS & LOGISTICS" />);
    expect(screen.getByText('NEXUS')).toBeDefined();
    expect(screen.getByText('3PL')).toBeDefined();
    expect(screen.getByText('ENTERPRISE WMS & LOGISTICS')).toBeDefined();

    rerender(<BrandLogo variant="light" iconOnly size={28} />);
    expect(screen.queryByText('NEXUS')).toBeNull();
    expect(screen.getByAltText('Nexus3PL')).toBeDefined();
  });

  it('Alert renders unified tones, title, testId, and dismissible callback', () => {
    const onDismiss = vi.fn();
    const { rerender } = render(
      <Alert tone="info" title="Sync Scheduled" dismissible onDismiss={onDismiss} data-testid="v2-alert">
        Manifests sync at 18:00 NPT.
      </Alert>,
    );

    const alert = screen.getByTestId('v2-alert');
    expect(alert.className).toContain('ui-alert-info');
    expect(alert.getAttribute('role')).toBe('status');
    expect(screen.getByText('Sync Scheduled')).toBeDefined();
    fireEvent.click(screen.getByRole('button', { name: /Dismiss alert/i }));
    expect(onDismiss).toHaveBeenCalledTimes(1);

    rerender(<Alert tone="danger">Critical breach</Alert>);
    expect(screen.getByRole('alert').className).toContain('ui-alert-danger');
    rerender(<Alert tone="warning">Low stock</Alert>);
    expect(screen.getByRole('status').className).toContain('ui-alert-warning');
    rerender(<Alert tone="success">Received</Alert>);
    expect(screen.getByRole('status').className).toContain('ui-alert-success');
  });

  it('KpiStatCard enforces evidence honesty across live, missing, zero, and restricted states', () => {
    const series = [
      { label: 'Mon', value: 120 },
      { label: 'Tue', value: 145 },
      { label: 'Wed', value: 162 },
    ];

    const { rerender } = render(
      <KpiStatCard
        testId="kpi-live"
        label="Inbound Received"
        value="1,248"
        unit="EA"
        delta={{ label: '+8.4%', tone: 'info' }}
        chartType="sparkline"
        trendSeries={series}
        evidenceState="live"
      />,
    );
    expect(screen.getByTestId('kpi-live').textContent).toContain('1,248');
    expect(screen.getByTestId('kpi-live').textContent).toContain('+8.4%');
    expect(screen.getByTestId('kpi-live').querySelector('.ui-kpi-card-chart')).not.toBeNull();

    rerender(
      <KpiStatCard
        testId="kpi-missing"
        label="Inbound Received"
        value="999"
        unit="EA"
        trendSeries={series}
        evidenceState="missing"
      />,
    );
    expect(screen.getByTestId('kpi-missing').textContent).toContain('—');
    expect(screen.getByTestId('kpi-missing').textContent).not.toContain('999');
    expect(screen.getByTestId('kpi-missing').querySelector('.ui-kpi-card-chart')).toBeNull();

    rerender(
      <KpiStatCard
        testId="kpi-restricted"
        restrictedTestId="kpi-redacted"
        label="Labor Velocity"
        value="42"
        unit="UPH"
        trendSeries={series}
        evidenceState="restricted"
      />,
    );
    expect(screen.getByTestId('kpi-redacted').textContent).toContain('Restricted');
    expect(screen.getByTestId('kpi-restricted').textContent).not.toContain('42');
    expect(screen.getByTestId('kpi-restricted').querySelector('.ui-kpi-card-chart')).toBeNull();

    rerender(
      <KpiStatCard
        testId="kpi-zero"
        label="Exceptions"
        evidenceState="zero"
        subtitle="Verified zero"
      />,
    );
    expect(screen.getByTestId('kpi-zero').textContent).toContain('0');
  });

  it('ForbiddenState renders unified 403 card with badge, message, and action', () => {
    const onBack = vi.fn();
    render(
      <ForbiddenState
        data-testid="test-forbidden"
        action={<Button variant="primary" onClick={onBack}>Return to Dashboard</Button>}
      >
        Missing required permission <code>billing:view</code>.
      </ForbiddenState>,
    );

    const card = screen.getByTestId('test-forbidden');
    expect(card.getAttribute('role')).toBe('alert');
    expect(card.textContent).toContain('403 FORBIDDEN');
    expect(card.textContent).toContain('Access Denied');
    expect(card.textContent).toContain('billing:view');
    fireEvent.click(screen.getByRole('button', { name: /Return to Dashboard/i }));
    expect(onBack).toHaveBeenCalledTimes(1);
  });

  it('NativeSelect supports value changes, invalid state, and ref forwarding', () => {
    const onChange = vi.fn();
    const ref = React.createRef<HTMLSelectElement>();
    render(
      <NativeSelect ref={ref} aria-label="Facility" invalid defaultValue="NP" onChange={onChange}>
        <option value="NP">Kathmandu (FAC-KTM1)</option>
        <option value="PKR">Pokhara (FAC-PKR1)</option>
      </NativeSelect>,
    );

    const select = screen.getByRole('combobox', { name: 'Facility' }) as HTMLSelectElement;
    expect(ref.current).toBe(select);
    expect(select.className).toContain('ui-select');
    expect(select.className).toContain('is-invalid');
    fireEvent.change(select, { target: { value: 'PKR' } });
    expect(onChange).toHaveBeenCalledTimes(1);
    expect(select.value).toBe('PKR');
  });

  it('legacy StatusBadge delegates cleanly onto unified v2 Badge tones', () => {
    const { rerender } = render(<LegacyStatusBadge label="Approved" variant="success" />);
    expect(screen.getByText('Approved').className).toContain('ui-badge-success');

    rerender(<LegacyStatusBadge label="Dispatched" variant="primary" />);
    expect(screen.getByText('Dispatched').className).toContain('ui-badge-info');

    rerender(<LegacyStatusBadge label="Draft" variant="secondary" />);
    expect(screen.getByText('Draft').className).toContain('ui-badge-neutral');
  });
});
