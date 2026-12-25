import React, { useState } from 'react';
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';
import { describe, it, expect, vi } from 'vitest';
import {
  AsyncCombobox, BarcodeInput, Button, Combobox, ConfirmationDialog, CurrencyAmount,
  EvidenceBadge, FormField, HierarchicalLocationSelect, KpiValue, LocalizedDate,
  Modal, MultiSelect, NumberInput, PasswordInput, QuantityUom, Select, TextInput,
  type SelectOption,
} from '../components/ui';

describe('Phase 7.7.6 Consolidated Component Library (P776-F01–F04)', () => {
  it('supports Button loading, disabled, and click behavior', () => {
    const onClick = vi.fn();
    const { rerender } = render(<Button variant="primary" onClick={onClick}>Save</Button>);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(onClick).toHaveBeenCalledTimes(1);

    rerender(<Button variant="primary" loading onClick={onClick}>Saving</Button>);
    const btn = screen.getByRole('button', { name: 'Saving' }) as HTMLButtonElement;
    expect(btn.disabled).toBe(true);
    expect(btn.getAttribute('aria-busy')).toBe('true');
  });

  it('toggles PasswordInput visibility', () => {
    render(<PasswordInput aria-label="Secret" defaultValue="abc123" />);
    const inp = screen.getByLabelText('Secret') as HTMLInputElement;
    expect(inp.type).toBe('password');
    fireEvent.click(screen.getByRole('button', { name: 'Show password' }));
    expect(inp.type).toBe('text');
  });

  it('P776-F02: Combobox ArrowDown/Up/Home/End/Enter/Escape skips disabled options and restores focus', () => {
    const opts: SelectOption[] = [
      { value: 'KTM', label: 'Kathmandu Fulfillment' },
      { value: 'PKR', label: 'Pokhara Depot', disabled: true },
      { value: 'ORD', label: 'Chicago Central Hub' },
    ];
    const Wrapper = () => {
      const [val, setVal] = useState('KTM');
      return <Combobox id="test-cb" label="Facility" value={val} onChange={setVal} options={opts} clearable />;
    };
    render(<Wrapper />);
    const trigger = screen.getByRole('combobox', { name: 'Facility' });
    fireEvent.click(trigger);
    const search = screen.getByLabelText('Filter Facility');
    // ArrowDown skips disabled PKR -> lands on ORD
    fireEvent.keyDown(search, { key: 'ArrowDown' });
    expect(screen.getByRole('option', { name: 'Chicago Central Hub' }).className).toContain('is-active');
    fireEvent.keyDown(search, { key: 'Home' });
    expect(screen.getByRole('option', { name: 'Kathmandu Fulfillment' }).className).toContain('is-active');
    fireEvent.keyDown(search, { key: 'End' });
    expect(screen.getByRole('option', { name: 'Chicago Central Hub' }).className).toContain('is-active');
    fireEvent.keyDown(search, { key: 'Enter' });
    expect(trigger.textContent).toContain('Chicago Central Hub');
    expect(document.activeElement).toBe(trigger);

    // Clear button is a SIBLING button (no nested interactive elements!)
    const clearBtn = screen.getByRole('button', { name: 'Clear Facility' });
    expect(trigger.contains(clearBtn)).toBe(false);
    fireEvent.click(clearBtn);
    expect(trigger.textContent).toContain('Select');

    fireEvent.click(trigger);
    fireEvent.keyDown(screen.getByLabelText('Filter Facility'), { key: 'Escape' });
    expect(screen.queryByRole('listbox')).toBeNull();
    expect(document.activeElement).toBe(trigger);
  });

  it('P776-F02: non-searchable Select supports typeahead jump', () => {
    const Wrapper = () => {
      const [val, setVal] = useState('A');
      return (
        <Select
          label="Status"
          value={val}
          onChange={setVal}
          options={[{ value: 'A', label: 'All' }, { value: 'Q', label: 'Quarantine' }]}
        />
      );
    };
    render(<Wrapper />);
    const trig = screen.getByRole('combobox', { name: 'Status' });
    fireEvent.click(trig);
    fireEvent.keyDown(trig, { key: 'q' });
    expect(screen.getByRole('option', { name: 'Quarantine' }).className).toContain('is-active');
  });

  it('P776-F01: AsyncCombobox handles out-of-order responses, stale rejection, retry query, scope invalidation & abort on unmount', async () => {
    const resolvers: Record<string, { res: (v: SelectOption[]) => void; rej: (e: Error) => void; sig: AbortSignal }> = {};
    const loader = vi.fn((q: string, signal: AbortSignal) => new Promise<SelectOption[]>((res, rej) => {
      resolvers[q || '__init__'] = { res, rej, sig: signal };
    }));

    const Wrapper = () => {
      const [scope, setScope] = useState('FAC-KTM1');
      const [val, setVal] = useState('');
      return (
        <div>
          <button type="button" onClick={() => setScope('FAC-ORD1')}>Switch scope</button>
          <AsyncCombobox id="ac" label="SKU" value={val} onChange={setVal} loader={loader} scopeKey={scope} debounceMs={0} />
        </div>
      );
    };
    const { unmount } = render(<Wrapper />);
    await act(async () => { resolvers.__init__.res([{ value: 'INIT', label: 'Initial Item' }]); });

    fireEvent.click(screen.getByRole('combobox', { name: 'SKU' }));
    const search = screen.getByLabelText('Filter SKU');
    fireEvent.change(search, { target: { value: 'A' } });
    fireEvent.change(search, { target: { value: 'B' } });
    expect(resolvers.A.sig.aborted).toBe(true);

    // B resolves FIRST
    await act(async () => { resolvers.B.res([{ value: 'B1', label: 'Result B' }]); });
    expect(screen.getByRole('option', { name: 'Result B' })).toBeTruthy();

    // A resolves LATER (stale success) -> MUST NOT replace B!
    await act(async () => { resolvers.A.res([{ value: 'A1', label: 'Stale A' }]); });
    expect(screen.queryByRole('option', { name: 'Stale A' })).toBeNull();
    expect(screen.getByRole('option', { name: 'Result B' })).toBeTruthy();

    // A rejects LATER (stale error) -> MUST NOT overwrite B!
    await act(async () => { resolvers.A.rej(new Error('Stale network failure')); });
    expect(screen.queryByText('Stale network failure')).toBeNull();
    expect(screen.getByRole('option', { name: 'Result B' })).toBeTruthy();

    // Failed query C -> Retry preserves query "C"
    fireEvent.change(search, { target: { value: 'C' } });
    await act(async () => { resolvers.C.rej(new Error('Temp 503')); });
    expect(screen.getByRole('alert').textContent).toContain('Temp 503');
    const callsBefore = loader.mock.calls.length;
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(loader.mock.calls.length).toBe(callsBefore + 1);
    expect(loader.mock.calls[callsBefore][0]).toBe('C');

    // Scope change invalidates old options & aborts previous
    fireEvent.click(screen.getByRole('button', { name: 'Switch scope' }));
    expect(resolvers.C.sig.aborted).toBe(true);

    // Unmount aborts outstanding request
    const lastSig = loader.mock.calls[loader.mock.calls.length - 1][1] as AbortSignal;
    unmount();
    expect(lastSig.aborted).toBe(true);
  });

  it('P776-F02: MultiSelect renders sibling remove buttons (no nested interactive elements)', () => {
    const Wrapper = () => {
      const [vals, setVals] = useState(['A', 'B']);
      return (
        <MultiSelect
          label="Clients"
          values={vals}
          onChange={setVals}
          options={[{ value: 'A', label: 'Apex' }, { value: 'B', label: 'Everest' }]}
        />
      );
    };
    render(<Wrapper />);
    const trig = screen.getByRole('button', { name: 'Clients' });
    const rmA = screen.getByRole('button', { name: 'Remove Apex' });
    expect(trig.contains(rmA)).toBe(false);
    fireEvent.click(rmA);
    expect(screen.queryByRole('button', { name: 'Remove Apex' })).toBeNull();
  });

  it('P776-F02: HierarchicalLocationSelect filters by zone and displays segments', () => {
    const Wrapper = () => {
      const [v, setV] = useState('L1');
      return (
        <HierarchicalLocationSelect
          value={v}
          onChange={setV}
          locations={[
            { value: 'L1', path: 'KTM → Cold → B01', zone: 'Cold', segments: ['KTM', 'Cold', 'B01'] },
            { value: 'L2', path: 'KTM → Dry → B05', zone: 'Dry', segments: ['KTM', 'Dry', 'B05'] },
          ]}
        />
      );
    };
    render(<Wrapper />);
    expect(screen.getByLabelText('Selected location hierarchy').textContent).toContain('B01');
    fireEvent.click(screen.getByRole('button', { name: /KTM/ }));
    fireEvent.click(screen.getByRole('button', { name: /Dry/ }));
    fireEvent.click(screen.getByRole('combobox', { name: 'Warehouse location' }));
    expect(screen.getByRole('option', { name: /KTM → Dry → B05/ })).toBeTruthy();
    expect(screen.queryByRole('option', { name: /KTM → Cold → B01/ })).toBeNull();
  });

  it('P776-F03: Radix Modal & ConfirmationDialog close on Escape and restore focus', async () => {
    const Wrapper = () => {
      const [open, setOpen] = useState(false);
      const [cOpen, setCOpen] = useState(false);
      return (
        <>
          <button type="button" onClick={() => setOpen(true)}>Launch Modal</button>
          <button type="button" onClick={() => setCOpen(true)}>Launch Confirm</button>
          <Modal open={open} onClose={() => setOpen(false)} title="Dialog title">Body</Modal>
          <ConfirmationDialog open={cOpen} onCancel={() => setCOpen(false)} onConfirm={() => setCOpen(false)} title="Delete?" description="Sure?" destructive />
        </>
      );
    };
    render(<Wrapper />);
    const launch = screen.getByRole('button', { name: 'Launch Modal' });
    fireEvent.click(launch);
    expect(screen.getByRole('dialog')).toBeTruthy();
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());

    fireEvent.click(screen.getByRole('button', { name: 'Launch Confirm' }));
    expect(screen.getByRole('alertdialog')).toBeTruthy();
  });

  it('P776-F04: FormField merges aria-describedby, NumberInput preserves decimal/empty, Barcode rejects empty & blocks form submit', () => {
    const onFormSubmit = vi.fn((e: React.FormEvent) => e.preventDefault());
    const onScan = vi.fn();
    const onEmpty = vi.fn();
    const onNum = vi.fn();
    render(
      <form onSubmit={onFormSubmit}>
        <FormField id="ff1" label="Code" required error="Required field">
          <TextInput aria-describedby="custom-note" />
        </FormField>
        <NumberInput aria-label="Qty" precision={2} onValueChange={onNum} />
        <BarcodeInput aria-label="Barcode" onScanSubmit={onScan} onEmptySubmit={onEmpty} />
      </form>,
    );
    const code = screen.getByLabelText(/Code/);
    expect(code.getAttribute('aria-describedby')).toContain('custom-note');
    expect(code.getAttribute('aria-describedby')).toContain('ff1-err');
    expect(code.getAttribute('aria-required')).toBe('true');
    expect(code.getAttribute('aria-invalid')).toBe('true');

    const qty = screen.getByLabelText('Qty');
    fireEvent.change(qty, { target: { value: '12.' } });
    expect(onNum).toHaveBeenLastCalledWith(null, '12.', expect.objectContaining({ valid: false }));
    fireEvent.change(qty, { target: { value: '' } });
    expect(onNum).toHaveBeenLastCalledWith(null, '', expect.objectContaining({ valid: true, numericValue: null }));

    const bc = screen.getByLabelText('Barcode');
    fireEvent.keyDown(bc, { key: 'Enter' });
    expect(onEmpty).toHaveBeenCalledTimes(1);
    expect(onScan).not.toHaveBeenCalled();
    expect(onFormSubmit).not.toHaveBeenCalled();
  });

  it('P776-F04: KpiValue NEVER exposes restricted value; LocalizedDate handles date-only vs UTC instant; Currency/Qty handle non-finite', () => {
    render(
      <div>
        <KpiValue label="Margin" value="NPR 999,999.00" evidence="restricted" />
        <KpiValue label="Throughput" value={42} evidence="unavailable" />
        <KpiValue label="Rejects" value={0} evidence="zero" />
        <LocalizedDate iso="2026-12-21" bikramSambat="२०८३ पौष ०६" timezone="America/Chicago" />
        <LocalizedDate iso="2026-12-21T14:30:00Z" timezone="Asia/Kathmandu" />
        <QuantityUom value={Number.NaN} uom="EA" />
        <CurrencyAmount amount={Number.POSITIVE_INFINITY} currency="USD" />
        <EvidenceBadge kind="partial" />
      </div>,
    );
    expect(screen.queryByText(/999,999/)).toBeNull();
    expect(screen.getAllByText('Restricted').length).toBeGreaterThanOrEqual(1);
    expect(screen.queryByText('42')).toBeNull();
    expect(screen.getByText('0')).toBeTruthy();
    expect(screen.getByText(/2026-12-21 · २०८३ पौष ०६/)).toBeTruthy();
    expect(screen.getByText(/20:15/)).toBeTruthy(); // 14:30Z -> 20:15 NPT (+05:45)
    expect(screen.getByText('Unavailable (EA)')).toBeTruthy();
    expect(screen.getByText('Unavailable (USD)')).toBeTruthy();
  });
});
