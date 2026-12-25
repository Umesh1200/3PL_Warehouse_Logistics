# Automated Visual QA — Defect Classification Model

## 1. Severity Levels

| Severity | Definition | Examples |
| --- | --- | --- |
| **P0** | Confidentiality exposure, incorrect tenant visibility, data integrity risk, or critical failure. | Cross-tenant data leak, Staff-only metric rendered to Client. |
| **P1** | Inaccessible critical action, unusable workflow, wrong route identity, or blocking UI failure. | Uncaught `pageerror`, HTTP 5xx, modal button clipped/unreachable, `DashboardPage` fallback on admin route, unexpected `/login` redirect, `axe` `critical` violation, stuck loading spinner. |
| **P2** | Significant usability, accessibility, layout, readability, or consistency issue. | Horizontal page overflow, touch target `< 24×24px`, empty chart container with no notice, `axe` `serious` violation, off-screen dropdown, HTTP 4xx unexpected error, repeated request loop. |
| **P3** | Cosmetic polish and minor visual inconsistency. | Clipped text review candidate, minor spacing/alignment, `axe` `moderate`/`minor` violation, benign aborted request review candidate. |

## 2. Finding Statuses
- `confirmed-defect` — Reproducible deterministic issue (overflow, axe violation, HTTP 5xx, uncaught JS error, route mismatch).
- `review-candidate` — Heuristic finding requiring human/AI confirmation (overlapping buttons, obstructed click target, text clip, aborted API).
- `intentional-behavior` — Verified acceptable pattern (e.g., `overflow-x: auto` table scroll container, legitimate `No Active Inventory` notice, expected `404` on invalid public tracking token).
- `environment-blocked` — Could not execute due to missing local/CI dependency.
- `permission-restricted` — Correctly blocked for caller role (e.g., Client accessing Workforce Intelligence).
- `unsupported-scenario` — Persona or fixture not provisioned in environment.
- `regression` / `resolved` — Lifecycle tracking across approved baselines.

## 3. Baseline Governance
Three distinct states are enforced:
1. **Discovery screenshots** (`discovery-only-not-approved`): Current UI captures documenting defects for Phase 7.7.3.
2. **Candidate baselines**: Proposed post-redesign captures awaiting human review.
3. **Approved regression baselines**: Explicitly signed-off snapshots stored only after Phase 7.7.5+ approval.

Never silently regenerate or overwrite approved baselines.
