# Phase 7.7.7 — Concept D Application Shell & Navigation Evidence

- **Implementation SHA:** `0ccc8e43a9f2343bbcd8ce9137f55ade8d07d1e1`
- **Verification Mode:** Isolated synthetic API fixture (local WebApi `127.0.0.1:5000` offline)
- **Measured Expanded Sidebar:** `240px`
- **Measured Collapsed Rail:** `64px`
- **Measured Topbar Height:** `52px`
- **VQA-016 `GET /api/v1/schemas` across 3 routes:** `2`
- **Overflows (8 viewports):** `0`
- **A11y Scans (WCAG 2.2 AA):** `4`, Violations: `2`

| Screenshot | Requested | Decoded | DPR | Bytes |
| --- | --- | --- | ---: | ---: |
| ![Login desktop (1440×900)](screenshots/shell-login-desktop-1440x900.png) | `1440x900` | `1440x900` | 1 | 59,947 |
| ![Concept D expanded 240px sidebar & 52px header](screenshots/shell-expanded-superadmin-1440x900.png) | `1440x900` | `1440x900` | 1 | 234,503 |
| ![Searchable FacilitySelector open in topbar](screenshots/shell-facility-selector-1440x900.png) | `1440x900` | `1440x900` | 1 | 233,626 |
| ![Sidebar navigation search filtering](screenshots/shell-nav-search-1440x900.png) | `1440x900` | `1440x900` | 1 | 193,728 |
| ![Collapsed 64px icon navigation rail](screenshots/shell-collapsed-rail-1440x900.png) | `1440x900` | `1440x900` | 1 | 184,710 |
| ![Ctrl+K CommandPalette filtered](screenshots/shell-command-palette-1440x900.png) | `1440x900` | `1440x900` | 1 | 199,484 |
| ![User profile DropdownMenu open](screenshots/shell-profile-menu-1440x900.png) | `1440x900` | `1440x900` | 1 | 127,485 |
| ![ClientAdmin restricted navigation (admin routes hidden)](screenshots/shell-restricted-client-1440x900.png) | `1440x900` | `1440x900` | 1 | 98,733 |
| ![Tablet shell layout (768×1024 DPR=2)](screenshots/shell-tablet-768x1024.png) | `768x1024` | `1536x2048` | 2 | 361,907 |
| ![Mobile navigation drawer open (390×844 DPR=2)](screenshots/shell-mobile-drawer-390x844.png) | `390x844` | `780x1688` | 2 | 158,449 |
| ![Warehouse handheld shell (360×640 DPR=2)](screenshots/shell-handheld-360x640.png) | `360x640` | `720x1280` | 2 | 196,408 |
