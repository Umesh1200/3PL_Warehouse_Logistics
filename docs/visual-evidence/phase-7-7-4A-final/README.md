# Phase 7.7.4A Final — Concept D Visual Evidence (F01–F10 Remediated)

- **Implementation SHA:** `459be11a3a667e4d42ceae5021aad912edfce68a`
- **Curated Screenshots:** **38** full-resolution, losslessly optimized PNGs (manifest stores exact post-optimization byte counts & full 64-char SHA-256 digests)
- **Verification Summary:** [verification-summary.json](verification-summary.json)
- **Screenshot Manifest:** [manifest.json](manifest.json)
- **Self-Contained Gallery:** [gallery.html](gallery.html)
- **Original Baseline Preserved:** [../phase-7-7-4A/](../phase-7-7-4A/)

---

## Core Screens (9)

| Screen | Viewport | State | Preview |
| --- | --- | --- | --- |
| `dashboard` | `1440x900` | `default` | [<img src="screenshots/core-dashboard-1440x900.png" width="320" alt="Control Tower — Kathmandu (FAC-KTM1, NPR, BS dual date, clean shell)"/>](screenshots/core-dashboard-1440x900.png)<br/>Control Tower — Kathmandu (FAC-KTM1, NPR, BS dual date, clean shell) |
| `inventory` | `1440x900` | `default` | [<img src="screenshots/core-inventory-1440x900.png" width="320" alt="Inventory Balances — Status adjacent to pinned SKU, zero Actions overlap"/>](screenshots/core-inventory-1440x900.png)<br/>Inventory Balances — Status adjacent to pinned SKU, zero Actions overlap |
| `master` | `1440x900` | `default` | [<img src="screenshots/core-master-1440x900.png" width="320" alt="Country Master — Global ISO-3166 reference data"/>](screenshots/core-master-1440x900.png)<br/>Country Master — Global ISO-3166 reference data |
| `receiving` | `1440x900` | `default` | [<img src="screenshots/core-receiving-1440x900.png" width="320" alt="Inbound &amp; Receiving — UOM-partitioned totals (200 EA · 200 CS)"/>](screenshots/core-receiving-1440x900.png)<br/>Inbound & Receiving — UOM-partitioned totals (200 EA · 200 CS) |
| `analytics` | `1440x900` | `default` | [<img src="screenshots/core-analytics-1440x900.png" width="320" alt="Inventory &amp; SLA Analytics — Period KPIs, Actual vs Planned &amp; turn days"/>](screenshots/core-analytics-1440x900.png)<br/>Inventory & SLA Analytics — Period KPIs, Actual vs Planned & turn days |
| `components` | `1440x900` | `default` | [<img src="screenshots/core-components-1440x900.png" width="320" alt="Component Showcase — Local Inter + Devanagari, scoped locations"/>](screenshots/core-components-1440x900.png)<br/>Component Showcase — Local Inter + Devanagari, scoped locations |
| `login` | `1440x900` | `default` | [<img src="screenshots/core-login-1440x900.png" width="320" alt="Sign-In Screen — Commercial split layout"/>](screenshots/core-login-1440x900.png)<br/>Sign-In Screen — Commercial split layout |
| `tracking` | `1440x900` | `default` | [<img src="screenshots/core-tracking-1440x900.png" width="320" alt="Public Shipment Tracking — Privacy-masked timeline"/>](screenshots/core-tracking-1440x900.png)<br/>Public Shipment Tracking — Privacy-masked timeline |
| `dashboard` | `1440x900` | `facility-chicago` | [<img src="screenshots/core-dashboard-chicago-ord1-1440x900.png" width="320" alt="Control Tower — Chicago (FAC-ORD1, USD, Gregorian, scoped exceptions)"/>](screenshots/core-dashboard-chicago-ord1-1440x900.png)<br/>Control Tower — Chicago (FAC-ORD1, USD, Gregorian, scoped exceptions) |

## Remediation States (9)

| Screen | Viewport | State | Preview |
| --- | --- | --- | --- |
| `dashboard` | `1440x900` | `unavailable-table` | [<img src="screenshots/f01-dashboard-unavailable-table.png" width="320" alt="F01: Unavailable accessible chart table shows — (zero leaked live numbers)"/>](screenshots/f01-dashboard-unavailable-table.png)<br/>F01: Unavailable accessible chart table shows — (zero leaked live numbers) |
| `dashboard` | `1440x900` | `zero-pipeline-drawer` | [<img src="screenshots/f01-dashboard-zero-pipeline-drawer.png" width="320" alt="F01: Verified-zero pipeline drawer reports Idle / 0 queued"/>](screenshots/f01-dashboard-zero-pipeline-drawer.png)<br/>F01: Verified-zero pipeline drawer reports Idle / 0 queued |
| `dashboard` | `1440x900` | `stale` | [<img src="screenshots/f01-dashboard-stale.png" width="320" alt="F01: Stale snapshot distinguishes last successful sync vs last attempt"/>](screenshots/f01-dashboard-stale.png)<br/>F01: Stale snapshot distinguishes last successful sync vs last attempt |
| `dashboard` | `1440x900` | `restricted` | [<img src="screenshots/f01-dashboard-restricted.png" width="320" alt="F01: Restricted financial visibility redacts Cost-to-serve"/>](screenshots/f01-dashboard-restricted.png)<br/>F01: Restricted financial visibility redacts Cost-to-serve |
| `analytics` | `1440x900` | `period-7d` | [<img src="screenshots/f02-analytics-7d.png" width="320" alt="F02: Analytics 7-day window (6,410 units, 97.8% SLA)"/>](screenshots/f02-analytics-7d.png)<br/>F02: Analytics 7-day window (6,410 units, 97.8% SLA) |
| `analytics` | `1440x900` | `period-90d` | [<img src="screenshots/f02-analytics-90d.png" width="320" alt="F02: Analytics 90-day window (81,260 units, 96.9% SLA)"/>](screenshots/f02-analytics-90d.png)<br/>F02: Analytics 90-day window (81,260 units, 96.9% SLA) |
| `inventory` | `1440x900` | `filtered-expiring` | [<img src="screenshots/f05-inventory-filtered-unclipped.png" width="320" alt="F05: Filtered Inventory — Expiring badge fully clear of pinned Actions"/>](screenshots/f05-inventory-filtered-unclipped.png)<br/>F05: Filtered Inventory — Expiring badge fully clear of pinned Actions |
| `dashboard` | `1440x900` | `inspector-open` | [<img src="screenshots/f06-inspector-alt-i.png" width="320" alt="F06: Prototype controls open on demand via Alt+I (absent in normal view)"/>](screenshots/f06-inspector-alt-i.png)<br/>F06: Prototype controls open on demand via Alt+I (absent in normal view) |
| `components` | `1440x900` | `location-ktm-only` | [<img src="screenshots/f08-location-selector-ktm-only.png" width="320" alt="F08: Hierarchical location selector strictly scoped to FAC-KTM1 (zero Chicago bins)"/>](screenshots/f08-location-selector-ktm-only.png)<br/>F08: Hierarchical location selector strictly scoped to FAC-KTM1 (zero Chicago bins) |

## Interaction States (4)

| Screen | Viewport | State | Preview |
| --- | --- | --- | --- |
| `inventory` | `1440x900` | `detail-drawer` | [<img src="screenshots/int-inventory-detail-drawer.png" width="320" alt="Inventory slide-over detail drawer"/>](screenshots/int-inventory-detail-drawer.png)<br/>Inventory slide-over detail drawer |
| `inventory` | `1440x900` | `columns-dialog` | [<img src="screenshots/int-inventory-columns-dialog.png" width="320" alt="Column visibility dialog"/>](screenshots/int-inventory-columns-dialog.png)<br/>Column visibility dialog |
| `master` | `1440x900` | `validation-errors` | [<img src="screenshots/int-master-validation-errors.png" width="320" alt="Country Master modal inline validation errors"/>](screenshots/int-master-validation-errors.png)<br/>Country Master modal inline validation errors |
| `dashboard` | `1440x900` | `sidebar-collapsed` | [<img src="screenshots/int-sidebar-collapsed.png" width="320" alt="Collapsed 64px navigation icon rail"/>](screenshots/int-sidebar-collapsed.png)<br/>Collapsed 64px navigation icon rail |

## Responsive & Handheld (12)

| Screen | Viewport | State | Preview |
| --- | --- | --- | --- |
| `dashboard` | `1920x1080` | `responsive` | [<img src="screenshots/resp-dashboard-1920x1080.png" width="320" alt="dashboard at 1920×1080"/>](screenshots/resp-dashboard-1920x1080.png)<br/>dashboard at 1920×1080 |
| `inventory` | `1920x1080` | `responsive` | [<img src="screenshots/resp-inventory-1920x1080.png" width="320" alt="inventory at 1920×1080"/>](screenshots/resp-inventory-1920x1080.png)<br/>inventory at 1920×1080 |
| `dashboard` | `1366x768` | `responsive` | [<img src="screenshots/resp-dashboard-1366x768.png" width="320" alt="dashboard at 1366×768"/>](screenshots/resp-dashboard-1366x768.png)<br/>dashboard at 1366×768 |
| `inventory` | `1366x768` | `responsive` | [<img src="screenshots/resp-inventory-1366x768.png" width="320" alt="inventory at 1366×768"/>](screenshots/resp-inventory-1366x768.png)<br/>inventory at 1366×768 |
| `dashboard` | `768x1024` | `responsive` | [<img src="screenshots/resp-dashboard-768x1024.png" width="320" alt="dashboard at 768×1024"/>](screenshots/resp-dashboard-768x1024.png)<br/>dashboard at 768×1024 |
| `inventory` | `768x1024` | `responsive` | [<img src="screenshots/resp-inventory-768x1024.png" width="320" alt="inventory at 768×1024"/>](screenshots/resp-inventory-768x1024.png)<br/>inventory at 768×1024 |
| `dashboard` | `390x844` | `responsive` | [<img src="screenshots/resp-dashboard-390x844.png" width="320" alt="dashboard at 390×844"/>](screenshots/resp-dashboard-390x844.png)<br/>dashboard at 390×844 |
| `receiving` | `390x844` | `responsive` | [<img src="screenshots/resp-receiving-390x844.png" width="320" alt="receiving at 390×844"/>](screenshots/resp-receiving-390x844.png)<br/>receiving at 390×844 |
| `dashboard` | `360x640` | `responsive` | [<img src="screenshots/resp-dashboard-360x640.png" width="320" alt="dashboard at 360×640"/>](screenshots/resp-dashboard-360x640.png)<br/>dashboard at 360×640 |
| `inventory` | `360x640` | `responsive` | [<img src="screenshots/resp-inventory-360x640.png" width="320" alt="inventory at 360×640"/>](screenshots/resp-inventory-360x640.png)<br/>inventory at 360×640 |
| `receiving` | `360x640` | `responsive` | [<img src="screenshots/resp-receiving-360x640.png" width="320" alt="receiving at 360×640"/>](screenshots/resp-receiving-360x640.png)<br/>receiving at 360×640 |
| `dashboard` | `390x844` | `mobile-nav` | [<img src="screenshots/resp-mobile-nav-390x844.png" width="320" alt="Mobile navigation drawer at 390×844"/>](screenshots/resp-mobile-nav-390x844.png)<br/>Mobile navigation drawer at 390×844 |

## Before / After Comparisons (4)

| Screen | Viewport | State | Preview |
| --- | --- | --- | --- |
| `receiving` | `1440x900` | `before-f07` | [<img src="screenshots/before-f07-receiving-mixed-uom.png" width="320" alt="BEFORE (F07): Receiving summed 120 EA + 200 CS + 80 EA = 400"/>](screenshots/before-f07-receiving-mixed-uom.png)<br/>BEFORE (F07): Receiving summed 120 EA + 200 CS + 80 EA = 400 |
| `inventory` | `1440x900` | `before-f05` | [<img src="screenshots/before-f05-inventory-expiring-clip.png" width="320" alt="BEFORE (F05): Expiring badge clipped against pinned Actions"/>](screenshots/before-f05-inventory-expiring-clip.png)<br/>BEFORE (F05): Expiring badge clipped against pinned Actions |
| `components` | `1440x900` | `before-f08` | [<img src="screenshots/before-f08-location-mixed-facilities.png" width="320" alt="BEFORE (F08): Kathmandu selector included Chicago bins"/>](screenshots/before-f08-location-mixed-facilities.png)<br/>BEFORE (F08): Kathmandu selector included Chicago bins |
| `dashboard` | `1440x900` | `before-f06` | [<img src="screenshots/before-f06-dashboard-floating-inspector.png" width="320" alt="BEFORE (F06): Floating Inspector pill overlaid bottom-right"/>](screenshots/before-f06-dashboard-floating-inspector.png)<br/>BEFORE (F06): Floating Inspector pill overlaid bottom-right |


---

## Independent Evidence Integrity Check

```powershell
node prototypes/phase-7-7-4/tests/verify-evidence-integrity.mjs docs/visual-evidence/phase-7-7-4A-final
```
