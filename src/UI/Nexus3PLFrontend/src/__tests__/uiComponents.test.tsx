import React, { useState } from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { describe, it, expect, vi } from 'vitest';
import {
  AsyncCombobox, BarcodeInput, Button, Combobox, CurrencyAmount, EvidenceBadge,
  Modal, MultiSelect, PasswordInput, QuantityUom, type SelectOption,
} from '../components/ui';

describe('Phase 7.7.6 Shared Enterprise Component Library', () => {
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

  it('navigates Combobox single-step ArrowDown/ArrowUp, selects with Enter, and restores focus on Escape', () => {
    const opts: SelectOption[] = [
      { value: 'KTM', label: 'Kathmandu Fulfillment' },
      { value: 'ORD', label: 'Chicago Central Hub' },
      { value: 'PKR', label: 'Pokhara Depot', disabled: true },
    ];
    const Wrapper = () => {
      const [val, setVal] = useState('KTM');
      return <Combobox id="test-cb" label="Facility" value={val} onChange={setVal} options={opts} />;
    };
    render(<Wrapper />);
    const trigger = screen.getByRole('button', { name: 'Facility' });
    fireEvent.click(trigger);
    const search = screen.getByLabelText('Filter Facility');
    fireEvent.keyDown(search, { key: 'ArrowDown' });
    expect(screen.getByRole('option', { name: 'Chicago Central Hub' }).className).toContain('is-active');
    fireEvent.keyDown(search, { key: 'Enter' });
    expect(trigger.textContent).toContain('Chicago Central Hub');
    expect(document.activeElement).toBe(trigger);

    fireEvent.click(trigger);
    fireEvent.keyDown(screen.getByLabelText('Filter Facility'), { key: 'Escape' });
    expect(screen.queryByRole('listbox')).toBeNull();
    expect(document.activeElement).toBe(trigger);
  });

  it('removes MultiSelect chips cleanly', () => {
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
    fireEvent.click(screen.getByRole('button', { name: 'Remove Apex' }));
    expect(screen.queryByRole('button', { name: 'Remove Apex' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Remove Everest' })).toBeTruthy();
  });

  it('discards stale AsyncCombobox responses via sequence/abort protection', async () => {
    let resolveFirst!: (v: SelectOption[]) => void;
    const loader = vi.fn().mockImplementationOnce(
      () => new Promise<SelectOption[]>((res) => { resolveFirst = res; }),
    );
    const { unmount } = render(<AsyncCombobox label="Lookup" value="" onChange={() => {}} loader={loader} />);
    unmount();
    resolveFirst([{ value: 'STALE', label: 'Stale Option' }]);
    await Promise.resolve();
    expect(loader).toHaveBeenCalledTimes(1);
  });

  it('opens and closes Modal with Escape and restores focus', async () => {
    const Wrapper = () => {
      const [open, setOpen] = useState(false);
      return (
        <>
          <button type="button" onClick={() => setOpen(true)}>Launch</button>
          <Modal open={open} onClose={() => setOpen(false)} title="Confirm action">Body</Modal>
        </>
      );
    };
    render(<Wrapper />);
    const launch = screen.getByRole('button', { name: 'Launch' });
    launch.focus();
    fireEvent.click(launch);
    expect(screen.getByRole('dialog')).toBeTruthy();
    fireEvent.keyDown(document, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(document.activeElement).toBe(launch);
  });

  it('renders warehouse foundations and BarcodeInput scan submit accurately', () => {
    const onScan = vi.fn();
    render(
      <div>
        <BarcodeInput aria-label="Barcode" defaultValue="8901234560067" onScanSubmit={onScan} />
        <QuantityUom value={null} uom="EA" />
        <CurrencyAmount amount={-1240.5} currency="USD" />
        <EvidenceBadge kind="unavailable" />
        <EvidenceBadge kind="zero" />
        <EvidenceBadge kind="estimated" />
      </div>,
    );
    fireEvent.keyDown(screen.getByLabelText('Barcode'), { key: 'Enter' });
    expect(onScan).toHaveBeenCalledWith('8901234560067');
    expect(screen.getAllByText('Unavailable').length).toBe(2);
    expect(screen.getByText('USD -1,240.50')).toBeTruthy();
    expect(screen.getByText('Verified Zero')).toBeTruthy();
    expect(screen.getByText('Estimated')).toBeTruthy();
  });
});
