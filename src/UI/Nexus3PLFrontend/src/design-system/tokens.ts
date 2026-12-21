/**
 * Typed contract for Nexus3PL production design-system foundations.
 * Mirrors CSS custom properties in src/design-system/*.css for future user preference
 * persistence and responsive layout logic.
 */

export type DensityMode = 'compact' | 'comfortable' | 'touch';

export const DENSITY_MODES: readonly DensityMode[] = ['compact', 'comfortable', 'touch'] as const;

export const DEFAULT_DENSITY: DensityMode = 'compact';

export const BREAKPOINTS = {
  fullHd: 1920,
  desktop: 1440,
  laptop: 1366,
  tabletLandscape: 1024,
  tabletPortrait: 768,
  mobile: 390,
  smallMobile: 360,
  handheldHeight: 640,
} as const;

export const SHELL_DIMENSIONS = {
  sidebarExpandedPx: 240,
  sidebarCollapsedPx: 64,
  topbarHeightPx: 52,
  touchTargetMinPx: 44,
} as const;

export type EvidenceState = 'live' | 'missing' | 'stale' | 'restricted' | 'zero';

export const DENSITY_STORAGE_KEY = 'nexus3pl_ui_density_preference';

export function applyDensityAttribute(root: HTMLElement, mode: DensityMode): void {
  root.setAttribute('data-ds-density', mode);
}
