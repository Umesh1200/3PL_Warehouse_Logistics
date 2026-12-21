# Phase 7.7.6 — Component API Reference

Import from `src/components/ui`:

| Module | Exports |
| --- | --- |
| `Button.tsx` | `Button` (`primary` \| `secondary` \| `ghost` \| `danger`, `sm` \| `md` \| `lg`, `loading`), `IconButton`, `ButtonGroup` |
| `Inputs.tsx` | `FormField` (auto-wires `htmlFor`/`id`/`aria-describedby`), `FieldLabel`, `FieldHint`, `FieldError`, `TextInput`, `Textarea`, `SearchInput`, `NumberInput`, `PasswordInput`, `Checkbox`, `RadioGroup`, `Switch` |
| `Display.tsx` | `Badge`, `StatusBadge`, `Avatar`, `Divider`, `Spinner`, `Skeleton`, `Alert`, `EmptyState`, `ErrorState`, `LoadingState`, `Card`, `Section`, `PageHeader`, `Breadcrumb`, `Pagination`, `Tabs`, `SegmentedControl`, `Collapsible`, `Accordion` |
| `Overlays.tsx` | `Tooltip`, `Popover`, `DropdownMenu`, `Modal` / `Dialog`, `Drawer` / `Sheet`, `ConfirmationDialog`, `ToastProvider`, `useToast` |
| `Selectors.tsx` | `Select`, `Combobox` (single-step keyboard, search, clear, flip, disabled), `MultiSelect` (removable chips), `AsyncCombobox` (`AbortController` + monotonic sequence stale-response protection), `HierarchicalLocationSelect`, `FacilitySelector`, `ClientSelector`, `CountryCurrencySelector` |
| `Warehouse.tsx` | `BarcodeInput` (scanner-friendly, `onScanSubmit`), `QuantityUom`, `CurrencyAmount`, `LocalizedDate`, `EvidenceBadge` (`live` \| `zero` \| `unavailable` \| `restricted` \| `stale` \| `partial` \| `estimated` \| `unverified`), `KpiValue` |
