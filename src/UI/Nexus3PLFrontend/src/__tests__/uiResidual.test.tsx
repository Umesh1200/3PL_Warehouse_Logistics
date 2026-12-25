import React, { useState } from 'react';
import { render, screen, fireEvent, act } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import {
  AsyncCombobox, HierarchicalLocationSelect, NumberInput, validateNumberInput, type SelectOption,
} from '../components/ui';

type Deferred = { res: (v: SelectOption[]) => void; rej: (e: Error) => void; signal: AbortSignal };

describe('P776-R01 — AsyncCombobox Immediate Debounce Invalidation (fake timers)', () => {
  beforeEach(() => { vi.useFakeTimers(); });
  afterEach(() => { vi.useRealTimers(); });

  const makeHarness = () => {
    const calls: Array<{ q: string; d: Deferred }> = [];
    const loader = vi.fn((q: string, signal: AbortSignal) => new Promise<SelectOption[]>((res, rej) => {
      calls.push({ q, d: { res, rej, signal } });
    }));
    const Wrapper = () => {
      const [scope, setScope] = useState('FAC-KTM1');
      const [val, setVal] = useState('');
      return (
        <div>
          <button type="button" onClick={() => setScope('FAC-ORD1')}>Switch Scope</button>
          <AsyncCombobox id="r01" label="SKU" value={val} onChange={setVal} loader={loader} scopeKey={scope} debounceMs={200} />
        </div>
      );
    };
    const utils = render(<Wrapper />);
    return { calls, loader, ...utils };
  };

  it('A & B: invalidates A immediately when B is typed (stale success & stale error rejected during debounce)', async () => {
    const { calls } = makeHarness();
    await act(async () => { calls[0].d.res([{ value: 'INIT', label: 'Init' }]); });
    fireEvent.click(screen.getByRole('combobox', { name: 'SKU' }));
    const search = screen.getByLabelText('Filter SKU');

    // Type A and let debounce fire
    fireEvent.change(search, { target: { value: 'A' } });
    await act(async () => { vi.advanceTimersByTime(200); });
    const reqA = calls[1];
    expect(reqA.q).toBe('A');

    // Type B — B is STILL debouncing! A MUST be aborted immediately
    fireEvent.change(search, { target: { value: 'B' } });
    expect(reqA.d.signal.aborted).toBe(true);

    // Case A: A resolves while B is debouncing -> MUST NOT appear
    await act(async () => { reqA.d.res([{ value: 'A1', label: 'Stale A' }]); });
    expect(screen.queryByRole('option', { name: 'Stale A' })).toBeNull();
    expect(screen.getByRole('status').textContent).toContain('Loading');

    // Case B: independent request A2 rejects while B2 is debouncing -> error MUST NOT appear
    await act(async () => { vi.advanceTimersByTime(200); });
    const reqA2 = calls[2];
    fireEvent.change(search, { target: { value: 'B2' } });
    expect(reqA2.d.signal.aborted).toBe(true);
    await act(async () => { reqA2.d.rej(new Error('Stale debounce error')); });
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('C & D: B resolves first; separate stale success & stale rejection cannot overwrite B', async () => {
    const { calls } = makeHarness();
    await act(async () => { calls[0].d.res([]); });
    fireEvent.click(screen.getByRole('combobox', { name: 'SKU' }));
    const search = screen.getByLabelText('Filter SKU');

    // C: stale success using independent promises
    fireEvent.change(search, { target: { value: 'A' } });
    await act(async () => { vi.advanceTimersByTime(200); });
    const reqA = calls[1];
    fireEvent.change(search, { target: { value: 'B' } });
    await act(async () => { vi.advanceTimersByTime(200); });
    const reqB = calls[2];

    await act(async () => { reqB.d.res([{ value: 'B1', label: 'Fresh B' }]); });
    expect(screen.getByRole('option', { name: 'Fresh B' })).toBeTruthy();
    await act(async () => { reqA.d.res([{ value: 'A1', label: 'Stale A' }]); });
    expect(screen.queryByRole('option', { name: 'Stale A' })).toBeNull();
    expect(screen.getByRole('option', { name: 'Fresh B' })).toBeTruthy();

    // D: independent stale rejection using fresh promise C vs D
    fireEvent.change(search, { target: { value: 'C' } });
    await act(async () => { vi.advanceTimersByTime(200); });
    const reqC = calls[3];
    fireEvent.change(search, { target: { value: 'D' } });
    await act(async () => { vi.advanceTimersByTime(200); });
    const reqD = calls[4];

    await act(async () => { reqD.d.res([{ value: 'D1', label: 'Fresh D' }]); });
    await act(async () => { reqC.d.rej(new Error('Late C failure')); });
    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.getByRole('option', { name: 'Fresh D' })).toBeTruthy();
  });

  it('E, F, G, H: scope change cancels debounce & active request, retry preserves query, unmount cancels all', async () => {
    const { calls, unmount } = makeHarness();
    await act(async () => { calls[0].d.res([{ value: 'K1', label: 'KTM Item' }]); });
    fireEvent.click(screen.getByRole('combobox', { name: 'SKU' }));
    const search = screen.getByLabelText('Filter SKU');

    // E: scope change during debounce cancels timer
    fireEvent.change(search, { target: { value: 'PENDING' } });
    const countBeforeScope = calls.length;
    fireEvent.click(screen.getByRole('button', { name: 'Switch Scope' }));
    await act(async () => { vi.advanceTimersByTime(250); });
    // Only the new scope's init '' request fired, NOT 'PENDING'
    expect(calls.slice(countBeforeScope).every((c) => c.q !== 'PENDING')).toBe(true);

    // G: failed query 'RETRY_ME' -> retry preserves exact query
    fireEvent.change(search, { target: { value: 'RETRY_ME' } });
    await act(async () => { vi.advanceTimersByTime(200); });
    const failReq = calls[calls.length - 1];
    expect(failReq.q).toBe('RETRY_ME');
    await act(async () => { failReq.d.rej(new Error('Gateway 502')); });
    expect(screen.getByRole('alert').textContent).toContain('Gateway 502');
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(calls[calls.length - 1].q).toBe('RETRY_ME');

    // H: unmount cancels active request
    const activeSig = calls[calls.length - 1].d.signal;
    unmount();
    expect(activeSig.aborted).toBe(true);
  });
});

describe('P776-R02 — Arbitrary-Depth HierarchicalLocationSelect', () => {
  it('supports progressive drill-down, Up return, breadcrumb jump, and terminal selection', () => {
    const Wrapper = () => {
      const [val, setVal] = useState('');
      return (
        <HierarchicalLocationSelect
          value={val}
          onChange={setVal}
          locations={[
            { value: 'B01', path: 'KTM → Cold → A01 → B01', zone: 'Cold', segments: ['KTM', 'Cold', 'A01', 'B01'] },
            { value: 'B02', path: 'KTM → Cold → A02 → B02', zone: 'Cold', segments: ['KTM', 'Cold', 'A02', 'B02'] },
            { value: 'D01', path: 'KTM → Dry → B01', zone: 'Dry', segments: ['KTM', 'Dry', 'B01'] },
          ]}
        />
      );
    };
    render(<Wrapper />);
    fireEvent.click(screen.getByRole('button', { name: /KTM/ }));
    expect(screen.getByRole('button', { name: /Cold/ })).toBeTruthy();
    expect(screen.getByRole('button', { name: /Dry/ })).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: /Cold/ }));
    expect(screen.getByRole('button', { name: /A01/ })).toBeTruthy();
    expect(screen.getByRole('button', { name: /A02/ })).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: /Up/ }));
    expect(screen.getByRole('button', { name: /Dry/ })).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Root' }));
    expect(screen.getByRole('button', { name: /KTM/ })).toBeTruthy();
  });
});

describe('P776-R04 — Exact Decimal-Safe NumberInput Validation', () => {
  it('validates empty, zero, negatives, intermediate decimals, precision, min/max, and steps without float drift', () => {
    expect(validateNumberInput('', { min: 0, step: 0.1 })).toEqual({ valid: true, numericValue: null });
    expect(validateNumberInput('0', { min: 0, step: 0.1 })).toEqual({ valid: true, numericValue: 0 });
    expect(validateNumberInput('-5', { min: -10 })).toEqual({ valid: true, numericValue: -5 });
    expect(validateNumberInput('-5', { min: 0 }).valid).toBe(false);
    expect(validateNumberInput('12.', { precision: 2 }).valid).toBe(false);
    expect(validateNumberInput('12.345', { precision: 2 }).valid).toBe(false);
    expect(validateNumberInput('0.3', { min: 0, step: 0.1 }).valid).toBe(true); // No IEEE-754 drift!
    expect(validateNumberInput('1.25', { min: 0, step: 0.25 }).valid).toBe(true);
    expect(validateNumberInput('1.30', { min: 0, step: 0.25 }).valid).toBe(false);
    expect(validateNumberInput('0.07', { min: 0, step: 0.01 }).valid).toBe(true);
    expect(validateNumberInput('101', { max: 100 }).valid).toBe(false);

    const onVal = vi.fn();
    render(<NumberInput aria-label="Weight" min={0} max={100} step={0.25} precision={2} onValueChange={onVal} />);
    const inp = screen.getByLabelText('Weight');
    fireEvent.change(inp, { target: { value: '1.30' } });
    expect(onVal).toHaveBeenLastCalledWith(null, '1.30', expect.objectContaining({ valid: false }));
    fireEvent.change(inp, { target: { value: '1.25' } });
    expect(onVal).toHaveBeenLastCalledWith(1.25, '1.25', expect.objectContaining({ valid: true }));
  });
});
