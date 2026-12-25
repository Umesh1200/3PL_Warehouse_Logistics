# Phase 7.7.8 Visual Evidence — Dashboard & Control Tower

Curated rendered captures of the redesigned Concept D Production Control Tower (`/app/dashboard`) against the built `dist/` bundle.

| Capture | Viewport | State | Notes |
| --- | --- | --- | --- |
| [ct-live-1440x900.png](screenshots/ct-live-1440x900.png) | `1440×900` (full page) | Live populated | Unified 6-col KPI band, 4-stage pipeline, SLA monitor, SVG throughput chart, queues, launchpad; `0` axe violations |
| [ct-unavailable-1440x900.png](screenshots/ct-unavailable-1440x900.png) | `1440×900` | Projections unavailable | Amber alert + `—` KPIs + `Health Unavailable` (`VQA-004` fixed); `0` axe violations |
| [ct-hourly-table-1440x900.png](screenshots/ct-hourly-table-1440x900.png) | `1440×900` | Hourly table view | Accessible keyboard-focusable `<table>` toggle (`VQA-013` fixed) |
| [ct-live-1366x768.png](screenshots/ct-live-1366x768.png) | `1366×768` | Live populated | Laptop viewport, zero overflow |
| [ct-live-768x1024.png](screenshots/ct-live-768x1024.png) | `768×1024` | Live populated | Tablet `3×2` KPI band, zero overflow |
| [ct-live-390x844.png](screenshots/ct-live-390x844.png) | `390×844` | Live populated | Mobile `2×3` KPI band, zero overflow; `0` axe violations |
| [ct-live-360x640.png](screenshots/ct-live-360x640.png) | `360×640` | Live populated | Handheld stacked metadata, zero leading middots, zero overflow |

See [manifest.json](manifest.json) for full SHA-256 digests and exact byte sizes.
