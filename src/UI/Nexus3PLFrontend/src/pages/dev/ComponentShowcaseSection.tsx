import React, { useCallback, useRef, useState } from 'react';
import {
  Accordion, Alert, AsyncCombobox, Avatar, BarcodeInput, Breadcrumb, Button, ButtonGroup, Card, Checkbox,
  ClientSelector, ConfirmationDialog, CountryCurrencySelector, CurrencyAmount,
  Divider, Drawer, DropdownMenu, EmptyState, ErrorState, EvidenceBadge, FacilitySelector,
  FormField, HierarchicalLocationSelect, KpiValue, LoadingState, LocalizedDate, Modal,
  MultiSelect, NumberInput, PageHeader, Pagination, PasswordInput, Popover, QuantityUom,
  RadioGroup, SearchInput, Section, SegmentedControl, Select, Skeleton, Spinner, StatusBadge,
  Switch, Tabs, Textarea, TextInput, ToastProvider, useToast, type SelectOption,
} from '../../components/ui';

const FACILITIES = [
  { value: 'FAC-KTM1', label: 'FAC-KTM1 — Kathmandu Fulfillment Center (Nepal)', sublabel: 'Asia/Kathmandu · NPR' },
  { value: 'FAC-ORD1', label: 'FAC-ORD1 — Chicago Central Logistics Hub (United States)', sublabel: 'America/Chicago · USD' },
  { value: 'FAC-PKR1', label: 'FAC-PKR1 — Pokhara Regional Depot (Disabled)', sublabel: 'Asia/Kathmandu · NPR', disabled: true },
];

const CLIENTS = [
  { value: 'CLI-HSE', label: 'Himalayan Specialty Export & Cold-Storage Pvt. Ltd.', sublabel: 'CLI-HSE · NP' },
  { value: 'CLI-APX', label: 'Apex Retail Corporation', sublabel: 'CLI-APX · US' },
  { value: 'CLI-EVR', label: 'Everest Consumer Products', sublabel: 'CLI-EVR · NP' },
];

const LOCATIONS = [
  { value: 'LOC-KTM-C1', path: 'FAC-KTM1 → Cold-Chain → A01 → R02 → L1 → B01', zone: 'Cold Storage', segments: ['FAC-KTM1', 'Cold-Chain', 'A01', 'R02', 'L1', 'B01'] },
  { value: 'LOC-KTM-D2', path: 'FAC-KTM1 → Dry → A04 → R01 → L2 → B05', zone: 'Ambient Dry', segments: ['FAC-KTM1', 'Dry', 'A04', 'R01', 'L2', 'B05'] },
  { value: 'LOC-ORD-A1', path: 'FAC-ORD1 → Pharma → A02 → R03 → L1 → B02', zone: 'Cold Storage', segments: ['FAC-ORD1', 'Pharma', 'A02', 'R03', 'L1', 'B02'] },
];

const ASYNC_CATALOG: SelectOption[] = [
  { value: 'SKU-GEL-01', label: 'APX-GELATO-VANILLA-1L-COLDCHAIN-RESERVE', sublabel: 'Cold Storage · EA' },
  { value: 'SKU-TEA-02', label: 'HSE-TEA-ILAM-ORTHODOX-250G', sublabel: 'Ambient Dry · CS' },
  { value: 'SKU-OIL-03', label: 'APX-PREM-OLIVE-OIL-500ML', sublabel: 'Ambient Dry · EA' },
];

const COUNTRIES = [
  { value: 'NP-NPR', label: 'Nepal · NPR (नेपाल)', sublabel: 'Asia/Kathmandu · Bikram Sambat Dual' },
  { value: 'US-USD', label: 'United States · USD', sublabel: 'America/Chicago · Gregorian' },
];

const ShowcaseInner: React.FC = () => {
  const toast = useToast();
  const [tab, setTab] = useState('controls');
  const [seg, setSeg] = useState('day');
  const [search, setSearch] = useState('');
  const [checked, setChecked] = useState(true);
  const [sw, setSw] = useState(true);
  const [radio, setRadio] = useState('standard');
  const [fac, setFac] = useState('FAC-KTM1');
  const [cli, setCli] = useState('CLI-HSE');
  const [multi, setMulti] = useState<string[]>(['CLI-HSE', 'CLI-APX']);
  const [loc, setLoc] = useState('LOC-KTM-C1');
  const [country, setCountry] = useState('NP-NPR');
  const [statusFilter, setStatusFilter] = useState('ALL');
  const [asyncVal, setAsyncVal] = useState('');
  const [modalCountry, setModalCountry] = useState('NP-NPR');
  const [page, setPage] = useState(1);
  const [qtyRaw, setQtyRaw] = useState('120');
  const [qtyError, setQtyError] = useState<string | undefined>(undefined);

  const asyncLoader = useCallback(async (q: string, _signal: AbortSignal): Promise<SelectOption[]> => {
    const n = q.trim().toLowerCase();
    return n ? ASYNC_CATALOG.filter((o) => `${o.value} ${o.label}`.toLowerCase().includes(n)) : ASYNC_CATALOG;
  }, []);
  const [modalOpen, setModalOpen] = useState(false);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [confirmOpen, setConfirmOpen] = useState(false);
  const [skuInput, setSkuInput] = useState('');
  const [lastScan, setLastScan] = useState('None yet');
  const scanRef = useRef<HTMLInputElement>(null);

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      <PageHeader
        title="Shared Enterprise Component Library (Phase 7.7.6)"
        subtitle="Dev-only interactive showcase · Strictly excluded from production dist/"
        actions={<Button variant="primary" onClick={() => setModalOpen(true)}>Open modal</Button>}
      />
      <Breadcrumb items={['Design System', 'Phase 7.7.6', 'Component Showcase']} />

      <Tabs
        activeId={tab}
        onChange={setTab}
        items={[
          { id: 'controls', label: 'Controls & forms' },
          { id: 'selectors', label: 'Enterprise selectors' },
          { id: 'warehouse', label: 'Warehouse & overlays' },
        ]}
      />

      {tab === 'controls' && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
          <Section title="Buttons & button group" subtitle="Primary, secondary, ghost, danger, loading, disabled">
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8, alignItems: 'center' }}>
              <Button variant="primary">Primary</Button>
              <Button variant="secondary">Secondary</Button>
              <Button variant="ghost">Ghost</Button>
              <Button variant="danger">Delete</Button>
              <Button variant="primary" loading>Saving</Button>
              <Button variant="secondary" disabled>Disabled</Button>
              <ButtonGroup aria-label="View mode">
                <Button size="sm" variant="secondary">Day</Button>
                <Button size="sm" variant="secondary">Week</Button>
                <Button size="sm" variant="secondary">Month</Button>
              </ButtonGroup>
              <SegmentedControl value={seg} onChange={setSeg} items={[{ id: 'day', label: 'Compact' }, { id: 'all', label: 'Full' }]} />
              <Avatar initials="OS" label="Ops Supervisor" />
            </div>
          </Section>

          <Section title="Inputs, validation & toggles">
            <div className="ds-rev-grid-2">
              <FormField label="Search SKU or ASN" hint="Supports barcode prefix matching">
                <SearchInput value={search} onChange={(e) => setSearch(e.target.value)} onClear={() => setSearch('')} placeholder="Search…" />
              </FormField>
              <FormField label="Item code" required error="Item code must be at least 3 characters">
                <TextInput invalid defaultValue="AB" />
              </FormField>
              <FormField label="Quantity" error={qtyError}>
                <NumberInput
                  id="sc-qty"
                  value={qtyRaw}
                  min={0}
                  step={0.01}
                  onValueChange={(_val, raw, meta) => {
                    setQtyRaw(raw);
                    setQtyError(meta && !meta.valid ? meta.error : undefined);
                  }}
                />
              </FormField>
              <FormField label="Password">
                <PasswordInput defaultValue="SyntheticDemoOnly" />
              </FormField>
              <FormField label="Notes (read-only)">
                <Textarea readOnly defaultValue="Cold-chain intake verified at DOOR-02." />
              </FormField>
              <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
                <Checkbox label="Require lot/expiry scan" checked={checked} onChange={(e) => setChecked(e.target.checked)} />
                <Switch label="Auto-sync shift telemetry" checked={sw} onChange={setSw} />
                <RadioGroup name="ship-mode" aria-label="Dispatch priority" value={radio} onChange={setRadio} options={[{ value: 'standard', label: 'Standard dispatch' }, { value: 'urgent', label: 'Urgent cold-chain' }]} />
              </div>
            </div>
          </Section>

          <Section title="Alerts, badges & feedback states">
            <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6 }}>
                <StatusBadge status="Available" />
                <StatusBadge status="Expiring" />
                <StatusBadge status="Quarantine" />
                <StatusBadge status="In Transit" />
                <Spinner label="Syncing" />
                <Skeleton width={120} height={18} />
              </div>
              <Alert tone="warning" title="Stale snapshot">Last successful sync was 14 minutes ago.</Alert>
              <Divider />
              <div className="ds-rev-grid-2">
                <EmptyState title="No matching records" description="Adjust filters to view inventory." />
                <ErrorState message="Projection service unavailable." onRetry={() => toast.push('Retry triggered')} />
              </div>
              <LoadingState label="Checking facility availability…" />
              <Pagination page={page} totalPages={4} totalItems={38} onPageChange={setPage} />
              <Accordion items={[{ id: 'a1', title: 'Keyboard shortcuts', content: 'Use ArrowDown/ArrowUp for single-step selector navigation, Enter to confirm, Escape to close.' }]} />
            </div>
          </Section>
        </div>
      )}

      {tab === 'selectors' && (
        <Section title="Premium enterprise selectors" subtitle="Single-step keyboard nav, search by code/name, chips, disabled options">
          <div className="ds-rev-grid-2">
            <FormField label="Facility selector (Nepal & US)">
              <FacilitySelector id="sc-fac" value={fac} onChange={setFac} options={FACILITIES} clearable />
            </FormField>
            <FormField label="Client selector">
              <ClientSelector id="sc-cli" value={cli} onChange={setCli} options={CLIENTS} />
            </FormField>
            <FormField label="Multi-select clients (removable chips)">
              <MultiSelect id="sc-multi" label="Selected clients" values={multi} onChange={setMulti} options={CLIENTS} />
            </FormField>
            <FormField label="Hierarchical location selector">
              <HierarchicalLocationSelect value={loc} onChange={setLoc} locations={LOCATIONS} />
            </FormField>
            <FormField label="Country / Currency (English & नेपाली)">
              <CountryCurrencySelector id="sc-country" value={country} onChange={setCountry} options={COUNTRIES} />
            </FormField>
            <FormField label="Non-searchable Select (typeahead enabled)">
              <Select
                id="sc-status"
                label="Status filter"
                value={statusFilter}
                onChange={setStatusFilter}
                options={[
                  { value: 'ALL', label: 'All statuses' },
                  { value: 'EXP', label: 'Expiring soon' },
                  { value: 'QUAR', label: 'Quarantine' },
                ]}
              />
            </FormField>
            <FormField label="Async server-filtered SKU lookup">
              <AsyncCombobox id="sc-async" label="SKU lookup" value={asyncVal} onChange={setAsyncVal} loader={asyncLoader} scopeKey={fac} clearable />
            </FormField>
          </div>
        </Section>
      )}

      {tab === 'warehouse' && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
          <Section title="Warehouse-specific foundations">
            <div className="ds-rev-grid-2">
              <FormField label="Barcode scanner input" hint={`Last scan: ${lastScan}`}>
                <BarcodeInput
                  ref={scanRef}
                  id="sc-barcode"
                  placeholder="Scan barcode and press Enter…"
                  value={skuInput}
                  onChange={(e) => setSkuInput(e.target.value)}
                  onScanSubmit={(code) => {
                    setLastScan(code || 'Empty scan');
                    setSkuInput('');
                    toast.push(`Scanned: ${code || 'empty'}`);
                    scanRef.current?.focus();
                  }}
                />
              </FormField>
              <Card>
                <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(140px, 1fr))', gap: 12 }}>
                  <KpiValue label="Cost-to-serve" value="NPR 18.40" sublabel="Per handled unit" evidence="estimated" />
                  <KpiValue label="Executive margin" value="NPR 999,999.00" sublabel="Redacted" evidence="restricted" />
                </div>
                <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8, marginTop: 10 }}>
                  <QuantityUom value={200} uom="EA" />
                  <CurrencyAmount amount={-1240.5} currency="USD" />
                  <LocalizedDate iso="2026-12-21T14:30:00Z" bikramSambat="२०८३ पौष ०६" timezone="Asia/Kathmandu" />
                </div>
                <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6, marginTop: 10 }}>
                  <EvidenceBadge kind="live" />
                  <EvidenceBadge kind="zero" />
                  <EvidenceBadge kind="unavailable" />
                  <EvidenceBadge kind="restricted" />
                  <EvidenceBadge kind="stale" />
                  <EvidenceBadge kind="partial" />
                  <EvidenceBadge kind="estimated" />
                  <EvidenceBadge kind="unverified" />
                </div>
              </Card>
            </div>
          </Section>

          <Section title="Overlays, menus & dialogs">
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8 }}>
              <Button variant="primary" onClick={() => setModalOpen(true)}>Open dialog</Button>
              <Button variant="secondary" onClick={() => setDrawerOpen(true)}>Open drawer</Button>
              <Button variant="danger" onClick={() => setConfirmOpen(true)}>Confirm destructive action</Button>
              <Button variant="secondary" onClick={() => toast.push('Prototype notification sent')}>Show toast</Button>
              <DropdownMenu triggerLabel="Actions menu" items={[{ id: '1', label: 'Inspect record', onSelect: () => toast.push('Inspect clicked') }, { id: '2', label: 'Export CSV', onSelect: () => toast.push('Export clicked') }]} />
              <Popover trigger={<Button variant="ghost">Info popover</Button>}>
                <span className="ui-hint">Escape or click outside dismisses this popover cleanly.</span>
              </Popover>
            </div>
          </Section>
        </div>
      )}

      <Modal open={modalOpen} onClose={() => setModalOpen(false)} title="Create country record" subtitle="Keyboard Escape closes topmost overlay and restores focus" footer={<><Button variant="secondary" onClick={() => setModalOpen(false)}>Cancel</Button><Button variant="primary" onClick={() => { setModalOpen(false); toast.push('Saved'); }}>Save</Button></>}>
        <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
          <FormField id="modal-country-name" label="Country name" required><TextInput id="modal-country-name" defaultValue="Nepal" /></FormField>
          <FormField label="Nested country / currency selector">
            <CountryCurrencySelector id="modal-country-sel" value={modalCountry} onChange={setModalCountry} options={COUNTRIES} />
          </FormField>
        </div>
      </Modal>
      <Drawer open={drawerOpen} onClose={() => setDrawerOpen(false)} title="Inventory lot details" footer={<Button variant="secondary" onClick={() => setDrawerOpen(false)}>Close</Button>}>
        <p className="ui-hint">Slide-over drawer using production elevation and Escape dismissal.</p>
      </Drawer>
      <ConfirmationDialog open={confirmOpen} onCancel={() => setConfirmOpen(false)} onConfirm={() => { setConfirmOpen(false); toast.push('Deactivated'); }} title="Deactivate facility?" description="This removes the facility from active selection lists in this demo only." confirmLabel="Deactivate" destructive />
    </div>
  );
};

export const ComponentShowcaseSection: React.FC = () => (
  <ToastProvider>
    <ShowcaseInner />
  </ToastProvider>
);
