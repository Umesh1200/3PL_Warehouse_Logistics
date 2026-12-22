# Phase 7.7.7 — Concept D Application Shell & Navigation Evidence

- **Implementation SHA:** `ba229cb48209b5cc3deb079a03507ccb962a3d31`
- **Verification Mode:** Isolated synthetic API fixture (local WebApi `127.0.0.1:5000` offline)
- **Measured Expanded Sidebar:** `240px`
- **Measured Collapsed Rail:** `64px`
- **Measured Topbar Height:** `52px`
- **VQA-016 `GET /api/v1/schemas` across 3 routes:** `2`
- **Overflows (8 viewports):** `0`
- **A11y Scans (WCAG 2.2 AA):** `4`, Violations: `0`

| Screenshot | Requested | Decoded | DPR | Bytes |
| --- | --- | --- | ---: | ---: |
| ![Login desktop (1440×900)](screenshots/shell-login-desktop-1440x900.png) | `1440x900` | `1440x900` | 1 | 59,947 |
| ![Concept D expanded 240px sidebar & 52px header](screenshots/shell-expanded-superadmin-1440x900.png) | `1440x900` | `1440x900` | 1 | 227,210 |
| ![Searchable FacilitySelector open in topbar](screenshots/shell-facility-selector-1440x900.png) | `1440x900` | `1440x900` | 1 | 231,167 |
| ![Sidebar navigation search filtering](screenshots/shell-nav-search-1440x900.png) | `1440x900` | `1440x900` | 1 | 197,791 |
| ![Collapsed 64px icon navigation rail](screenshots/shell-collapsed-rail-1440x900.png) | `1440x900` | `1440x900` | 1 | 186,527 |
| ![Ctrl+K CommandPalette filtered](screenshots/shell-command-palette-1440x900.png) | `1440x900` | `1440x900` | 1 | 199,401 |
| ![User profile DropdownMenu open](screenshots/shell-profile-menu-1440x900.png) | `1440x900` | `1440x900` | 1 | 129,254 |
| ![ClientAdmin restricted navigation (Countries & admin hidden everywhere)](screenshots/shell-restricted-client-1440x900.png) | `1440x900` | `1440x900` | 1 | 98,975 |
| ![Tablet shell layout (768×1024 DPR=2)](screenshots/shell-tablet-768x1024.png) | `768x1024` | `1536x2048` | 2 | 300,564 |
| ![Mobile navigation drawer open (390×844 DPR=2)](screenshots/shell-mobile-drawer-390x844.png) | `390x844` | `780x1688` | 2 | 162,124 |
| ![Warehouse handheld shell (360×640 DPR=2)](screenshots/shell-handheld-360x640.png) | `360x640` | `720x1280` | 2 | 186,342 |
