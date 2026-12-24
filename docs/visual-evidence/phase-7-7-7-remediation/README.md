# Phase 7.7.7 Remediation — Concept D Shell, Navigation & Login Evidence

- **Implementation SHA:** `9aadb8514f83949a022bb3e00b986fd8b7c531ab`
- **Verification Mode:** Isolated synthetic API fixture (local Docker/PostgreSQL/Redis/WebApi offline)
- **Measured Expanded Sidebar:** `240px`
- **Measured Collapsed Rail:** `64px`
- **Measured Topbar Height:** `52px`
- **Native Header `<select>`:** `0`
- **VQA-016 `GET /api/v1/schemas`:** initial `2`, incremental `0`
- **Production Bundle Dev/Prototype Excluded:** `true`
- **Overflows (8 viewports + mobile login):** `0`
- **A11y Scans (WCAG 2.2 AA):** `6`, Violations: `0`
- **Offline Gallery:** [gallery.html](gallery.html)

| Screenshot | Requested | Decoded | DPR | Bytes |
| --- | --- | --- | ---: | ---: |
| ![Concept D split login desktop (1440×900)](screenshots/shell-login-desktop-1440x900.png) | `1440x900` | `1440x900` | 1 | 87,005 |
| ![Concept D login HTTP 401 invalid credentials](screenshots/shell-login-invalid-1440x900.png) | `1440x900` | `1440x900` | 1 | 90,013 |
| ![Concept D login API initializing / retry state](screenshots/shell-login-unavailable-1440x900.png) | `1440x900` | `1440x900` | 1 | 101,207 |
| ![Concept D login mobile (390×844 DPR=2)](screenshots/shell-login-mobile-390x844.png) | `390x844` | `780x1688` | 2 | 128,499 |
| ![Concept D expanded 240px sidebar & 52px header](screenshots/shell-expanded-superadmin-1440x900.png) | `1440x900` | `1440x900` | 1 | 226,692 |
| ![Searchable FacilitySelector open in topbar](screenshots/shell-facility-selector-1440x900.png) | `1440x900` | `1440x900` | 1 | 223,445 |
| ![Sidebar navigation search filtering](screenshots/shell-nav-search-1440x900.png) | `1440x900` | `1440x900` | 1 | 192,348 |
| ![Collapsed 64px icon navigation rail](screenshots/shell-collapsed-rail-1440x900.png) | `1440x900` | `1440x900` | 1 | 182,413 |
| ![Ctrl+K CommandPalette filtered](screenshots/shell-command-palette-1440x900.png) | `1440x900` | `1440x900` | 1 | 198,577 |
| ![User profile DropdownMenu open](screenshots/shell-profile-menu-1440x900.png) | `1440x900` | `1440x900` | 1 | 128,467 |
| ![ClientAdmin restricted navigation (Countries & admin hidden everywhere)](screenshots/shell-restricted-client-1440x900.png) | `1440x900` | `1440x900` | 1 | 98,459 |
| ![Tablet shell layout (768×1024 DPR=2)](screenshots/shell-tablet-768x1024.png) | `768x1024` | `1536x2048` | 2 | 315,380 |
| ![Mobile navigation drawer open (390×844 DPR=2)](screenshots/shell-mobile-drawer-390x844.png) | `390x844` | `780x1688` | 2 | 162,360 |
| ![Warehouse handheld shell (360×640 DPR=2)](screenshots/shell-handheld-360x640.png) | `360x640` | `720x1280` | 2 | 186,743 |
