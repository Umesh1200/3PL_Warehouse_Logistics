# Phase 7.7.6 — Component Migration Guide

1. **Incremental opt-in:** All shared classes are prefixed `.ui-*` so unmigrated pages retain their existing appearance during Phases `7.7.7`–`7.7.14`.
2. **Replace native `<select>`:** Migrate facility, client, country, currency, and status dropdowns to `FacilitySelector`, `ClientSelector`, `CountryCurrencySelector`, `Combobox`, or `Select`. Keep data fetching and authorization outside the component.
3. **Wrap form controls in `<FormField>`:** Automatically provides `htmlFor`, `id`, required indicator (`*`), hint, and `role="alert"` error messaging.
4. **Use `<EvidenceBadge>` & `<KpiValue>`:** Always distinguish `zero`, `unavailable`, `restricted`, `stale`, `partial`, `estimated`, and `unverified` values — never render false zeroes.
5. **Preserve existing test hooks:** Keep `data-testid` attributes and accessible labels when migrating pages in subsequent phases.
