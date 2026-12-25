import React, { useState } from 'react';
import { render, screen, fireEvent, act } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import {
  AsyncCombobox, HierarchicalLocationSelect, NumberInput, validateNumberInput, type SelectOption, type LocationNode,
} from '../components/ui';

describe('P776-T01 / P776-T01-R01 — Exact BigInt Decimal Validation & Number Round-Trip', () => {
  it('rejects all originally reproduced and P776-T01-R01 precision-loss defects', () => {
    // Original P776-T01 cases
    expect(validateNumberInput('9007199254740993', { step: 2 }).valid).toBe(false);
    expect(validateNumberInput('1.0000000000000001', { max: 1 }).valid).toBe(false);
    expect(validateNumberInput('0.000001', { step: 0.0000003 }).valid).toBe(false);
    // P776-T01-R01 precision-changing Number conversion cases
    expect(validateNumberInput('9007199254740993.0', { step: 1 }).valid).toBe(false);
    expect(validateNumberInput('1.0000000000000001', {}).valid).toBe(false);
    expect(validateNumberInput('100000000000000.01', { step: 0.01 }).valid).toBe(false);
  });

  it('preserves valid decimal representations and normalizes insignificant trailing zeros', () => {
    expect(validateNumberInput('0.1', {})).toEqual({ valid: true, numericValue: 0.1 });
    expect(validateNumberInput('0.3', { min: 0, step: 0.1 })).toEqual({ valid: true, numericValue: 0.3 });
    expect(validateNumberInput('1.00', { step: 1 })).toEqual({ valid: true, numericValue: 1 });
    expect(validateNumberInput('12.3400', { step: 0.01 })).toEqual({ valid: true, numericValue: 12.34 });
    expect(validateNumberInput('-0.50', { min: -1, max: 0, step: 0.25 })).toEqual({ valid: true, numericValue: -0.5 });
    expect(validateNumberInput('0.0000009', { min: 0, step: 0.0000003 })).toEqual({ valid: true, numericValue: 0.0000009 });
    expect(validateNumberInput('1.5', { min: 0.5, step: 0.5 }).valid).toBe(true);
    expect(validateNumberInput('1.2', { min: 0.5, step: 0.5 }).valid).toBe(false);
    expect(validateNumberInput('9007199254740990', { step: 2 }).valid).toBe(true);
    expect(validateNumberInput('9007199254740992', { step: 2 }).valid).toBe(false); // exceeds MAX_SAFE_INTEGER
    expect(validateNumberInput('1'.repeat(45), { step: 1 }).valid).toBe(false); // unbounded input rejected
    expect(validateNumberInput('1.0', { step: 0 }).valid).toBe(false); // invalid step config
    expect(validateNumberInput('', { min: 0, step: 0.1 })).toEqual({ valid: true, numericValue: null });
    expect(validateNumberInput('12.', { precision: 2 }).valid).toBe(false);
  });

  it('prevents invalid precision-loss values from emitting numericValue through NumberInput', () => {
    const onValueChange = vi.fn();
    render(<NumberInput aria-label="Precision qty" step={0.01} onValueChange={onValueChange} />);
    const input = screen.getByLabelText('Precision qty');
    fireEvent.change(input, { target: { value: '100000000000000.01' } });
    expect(onValueChange).toHaveBeenCalledWith(null, '100000000000000.01', expect.objectContaining({ valid: false }));
    expect(input.getAttribute('aria-invalid')).toBe('true');
  });
});

describe('P776-T03 / P776-T03-R01 — AsyncCombobox Scope Switch (Independent Stale Success & Stale Rejection)', () => {
  beforeEach(() => { vi.useFakeTimers(); });
  afterEach(() => { vi.useRealTimers(); });

  it('aborts active request on scope change, rejects stale SUCCESS after new scope loads, and preserves selected label during filtering', async () => {
    type D = { q: string; res: (v: SelectOption[]) => void; rej: (e: Error) => void; signal: AbortSignal };
    const calls: D[] = [];
    const loader = vi.fn((q: string, signal: AbortSignal) => new Promise<SelectOption[]>((res, rej) => {
      calls.push({ q, res, rej, signal });
    }));

    const Wrapper = () => {
      const [scope, setScope] = useState('FAC-KTM1');
      const [val, setVal] = useState('');
      return (
        <div>
          <button type="button" onClick={() => setScope('FAC-ORD1')}>Change Facility</button>
          <AsyncCombobox id="t03-s" label="SKU" value={val} onChange={setVal} loader={loader} scopeKey={scope} debounceMs={100} />
        </div>
      );
    };
    render(<Wrapper />);
    await act(async () => { calls[0].res([{ value: 'K1', label: 'KTM Tea' }, { value: 'K2', label: 'KTM Gelato' }]); });

    // Select K1, then filter to something else -> selected label 'KTM Tea' MUST persist on trigger
    const trig = screen.getByRole('combobox', { name: 'SKU' });
    fireEvent.click(trig);
    fireEvent.click(screen.getByRole('option', { name: 'KTM Tea' }));
    expect(trig.textContent).toContain('KTM Tea');

    fireEvent.click(trig);
    fireEvent.change(screen.getByLabelText('Filter SKU'), { target: { value: 'Gelato' } });
    await act(async () => { vi.advanceTimersByTime(100); });
    const oldReq = calls[calls.length - 1];
    expect(oldReq.q).toBe('Gelato');

    // Switch scope WHILE oldReq is actively in flight
    fireEvent.click(screen.getByRole('button', { name: 'Change Facility' }));
    expect(oldReq.signal.aborted).toBe(true);
    expect(trig.textContent).not.toContain('KTM Tea');

    // New scope resolves
    const newReq = calls[calls.length - 1];
    await act(async () => { newReq.res([{ value: 'O1', label: 'ORD Pharma' }]); });
    expect(screen.getByRole('option', { name: 'ORD Pharma' })).toBeTruthy();

    // Independent stale SUCCESS after new scope loaded -> zero leak into options, selection, label, loading, or error
    await act(async () => { oldReq.res([{ value: 'LEAK', label: 'Leaked KTM' }]); });
    expect(screen.queryByRole('option', { name: 'Leaked KTM' })).toBeNull();
    expect(screen.getByRole('option', { name: 'ORD Pharma' })).toBeTruthy();
    expect(trig.textContent).not.toContain('KTM Tea');
    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.queryByText(/Loading/i)).toBeNull();
  });

  it('aborts active request on scope change and ignores independent stale REJECTION after new scope loads', async () => {
    type D = { q: string; res: (v: SelectOption[]) => void; rej: (e: Error) => void; signal: AbortSignal };
    const calls: D[] = [];
    const loader = vi.fn((q: string, signal: AbortSignal) => new Promise<SelectOption[]>((res, rej) => {
      calls.push({ q, res, rej, signal });
    }));

    const Wrapper = () => {
      const [scope, setScope] = useState('FAC-KTM1');
      const [val, setVal] = useState('');
      return (
        <div>
          <button type="button" onClick={() => setScope('FAC-ORD1')}>Change Facility</button>
          <AsyncCombobox id="t03-r" label="SKU" value={val} onChange={setVal} loader={loader} scopeKey={scope} debounceMs={100} />
        </div>
      );
    };
    render(<Wrapper />);
    await act(async () => { calls[0].res([{ value: 'K1', label: 'KTM Tea' }]); });

    const trig = screen.getByRole('combobox', { name: 'SKU' });
    fireEvent.click(trig);
    fireEvent.change(screen.getByLabelText('Filter SKU'), { target: { value: 'Tea' } });
    await act(async () => { vi.advanceTimersByTime(100); });
    const oldReq = calls[calls.length - 1];
    expect(oldReq.q).toBe('Tea');

    // Switch scope WHILE oldReq is actively in flight
    fireEvent.click(screen.getByRole('button', { name: 'Change Facility' }));
    expect(oldReq.signal.aborted).toBe(true);

    // New scope resolves cleanly
    const newReq = calls[calls.length - 1];
    await act(async () => { newReq.res([{ value: 'O1', label: 'ORD Pharma' }]); });
    expect(screen.getByRole('option', { name: 'ORD Pharma' })).toBeTruthy();

    // Independent stale REJECTION (never resolved first!) -> zero error banner, options intact
    await act(async () => { oldReq.rej(new Error('Old scope 500')); });
    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.getByRole('option', { name: 'ORD Pharma' })).toBeTruthy();
    expect(screen.queryByText(/Loading/i)).toBeNull();
  });
});

describe('P776-T03 — HierarchicalLocationSelect 4-Level Drill, Disabled Node & Dataset Reset', () => {
  const ktmLocs: LocationNode[] = [
    { value: 'BIN-1', path: 'FAC-KTM1 → Cold → A01 → R02 → BIN-1', zone: 'Cold', segments: ['FAC-KTM1', 'Cold', 'A01', 'R02', 'BIN-1'] },
    { value: 'BIN-2', path: 'FAC-KTM1 → Cold → A01 → R02 → BIN-2', zone: 'Cold', segments: ['FAC-KTM1', 'Cold', 'A01', 'R02', 'BIN-2'], disabled: true },
  ];
  const ordLocs: LocationNode[] = [
    { value: 'ORD-1', path: 'FAC-ORD1 → Ambient → B01 → ORD-1', zone: 'Ambient', segments: ['FAC-ORD1', 'Ambient', 'B01', 'ORD-1'] },
  ];

  it('drills through 4 levels, selects terminal ID, respects disabled node, and resets on dataset change', () => {
    const Wrapper = () => {
      const [locs, setLocs] = useState(ktmLocs);
      const [val, setVal] = useState('');
      return (
        <div>
          <span data-testid="selected-id">{val}</span>
          <button type="button" onClick={() => setLocs(ordLocs)}>Swap Dataset</button>
          <HierarchicalLocationSelect value={val} onChange={setVal} locations={locs} />
        </div>
      );
    };
    render(<Wrapper />);
    fireEvent.click(screen.getByRole('button', { name: /FAC-KTM1/ }));
    fireEvent.click(screen.getByRole('button', { name: /Cold/ }));
    fireEvent.click(screen.getByRole('button', { name: /A01/ }));
    fireEvent.click(screen.getByRole('button', { name: /R02/ }));

    // Open combobox at terminal level
    fireEvent.click(screen.getByRole('combobox', { name: 'Warehouse location' }));
    fireEvent.click(screen.getByRole('option', { name: /BIN-2/ })); // disabled!
    expect(screen.getByTestId('selected-id').textContent).toBe('');
    fireEvent.click(screen.getByRole('option', { name: /BIN-1/ }));
    expect(screen.getByTestId('selected-id').textContent).toBe('BIN-1');

    // Swap dataset -> clears stale hierarchy prefix AND stale BIN-1 selection
    fireEvent.click(screen.getByRole('button', { name: 'Swap Dataset' }));
    expect(screen.getByTestId('selected-id').textContent).toBe('');
    expect(screen.getByRole('button', { name: /FAC-ORD1/ })).toBeTruthy();
  });
});
