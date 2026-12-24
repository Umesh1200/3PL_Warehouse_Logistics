# Phase 7.7.15 — Accessibility & Performance Visual Evidence

- **Phase:** 7.7.15 — Accessibility and Performance
- **Generated:** `2026-12-24T10:20:05.502Z`
- **Verification Scope:** `13/13` Playwright + `@axe-core/playwright` (WCAG 2.0/2.1/2.2 A/AA) checks across public, authenticated, lazy-loaded, skip-link focus, and `prefers-reduced-motion` routes.
- **Outcome:** `ALL 13/13 PASS` — `0` axe violations, `0` console errors, `0` page errors, `0` horizontal overflows, `h1=1`, `main>=1`, dynamic `document.title` verified on every route.

## Curated Screenshots

| Preview | File | Route | Viewport | Bytes | JS Files (kB) | Axe | SHA-256 (full) |
| --- | --- | --- | --- | ---: | --- | ---: | --- |
| ![Landing](screenshots/public-landing-1440x900.png) | `screenshots/public-landing-1440x900.png` | `/` | `1440×900` | `293,467` | `4 (161.2 kB)` | `0` | `ec17bd3bebfe68bdb560fe0b8dc6684bcc4b676fd5feafa273543a035c733f73` |
| ![Login](screenshots/public-login-1440x900.png) | `screenshots/public-login-1440x900.png` | `/login` | `1440×900` | `67,102` | `4 (161.2 kB)` | `0` | `f88d74e27680d63633b107602a9b71d382a9cbbfc8446ba0e4ef48f1a3a7ffb2` |
| ![Tracking 1440](screenshots/public-tracking-1440x900.png) | `screenshots/public-tracking-1440x900.png` | `/track/TRK-DEMO-001` | `1440×900` | `48,118` | `7 (163.9 kB)` | `0` | `d7623c6fb67a9017ddc51882b50dbf9883f1c67b3cd7490266bea8d94a1b46b8` |
| ![Tracking 360](screenshots/public-tracking-360x640.png) | `screenshots/public-tracking-360x640.png` | `/track/TRK-DEMO-001` | `360×640` | `44,192` | `7 (163.9 kB)` | `0` | `01630eab70d0c1dce6feb097e4c116f8f2034e252992f890f5cbb22ff99269db` |
| ![Skip link](screenshots/a11y-skip-link-focus-1440x900.png) | `screenshots/a11y-skip-link-focus-1440x900.png` | `/app` *(Tab focus)* | `1440×900` | `204,032` | `4 (161.2 kB)` | `0` | `47767b178300586319f5cf820b8b2b1f3904c2f1013c34a790d75a9b4c60b049` |
| ![Receiving](screenshots/app-receiving-lazy-1440x900.png) | `screenshots/app-receiving-lazy-1440x900.png` | `/app/inbound/receiving` | `1440×900` | `101,425` | `5 (168.3 kB)` | `0` | `665b087f896cbc9e9d6672e95b8223e1abfda59a50596beae3e4ca6d801d7f85` |
| ![Users](screenshots/app-users-lazy-1440x900.png) | `screenshots/app-users-lazy-1440x900.png` | `/app/admin/users` | `1440×900` | `116,095` | `7 (164.6 kB)` | `0` | `0e3c99f9a4740a49636ecc3a880404bbb4d4fa20132d4ceeb28d81f0e691364f` |
| ![Slotting](screenshots/analytics-slotting-lazy-1440x900.png) | `screenshots/analytics-slotting-lazy-1440x900.png` | `/app/analytics/slotting` | `1440×900` | `193,959` | `8 (180.7 kB)` | `0` | `5b67bb6029530651fb0dc0864daeaf7db7678559fbce7a1ae0b9e281ab9ed42f` |

Full machine-readable audit data is recorded in [`manifest.json`](manifest.json).
