import { RouteCaptureResult } from './types';

export interface GlobalCoverageInput {
  totalManifestRoutes: number;
  selectedRouteIds: string[];
  currentBatchRouteIds: string[];
  plannedGlobalKeys: string[];
  plannedBatchKeys: string[];
  captures: RouteCaptureResult[];
}

export interface GlobalCoverageMetrics {
  totalManifestRoutes: number;
  selectedRoutesCount: number;
  currentBatchRoutesCount: number;
  plannedGlobalCombinations: number;
  plannedCurrentBatchCombinations: number;
  completedPrimaryCombinations: number;
  uniquePrimaryRoutesTested: number;
  passedCombinations: number;
  failedCombinations: number;
  blockedCombinations: number;
  skippedCombinations: number;
  missingCombinations: number;
  duplicateCombinations: number;
  additionalInteractionCaptures: number;
  additionalPersonaCaptures: number;
  recordingRows: number;
  selectedRouteCoveragePercent: number;
  selectedCombinationCoveragePercent: number;
  globalManifestRouteCoveragePercent: number;
  missingKeys: string[];
  duplicateKeys: string[];
  isComplete: boolean;
}

function roundPct(numerator: number, denominator: number): number {
  if (denominator <= 0) return 0;
  return Math.round((numerator / denominator) * 1000) / 10;
}

/**
 * Computes consistent, separated route and route-viewport combination coverage
 * across multi-batch Visual QA runs without ever mixing current-batch denominators
 * with accumulated global numerators or counting INT-* rows as business routes.
 */
export function computeGlobalCoverage(input: GlobalCoverageInput): GlobalCoverageMetrics {
  const selectedRouteSet = new Set(input.selectedRouteIds);
  const currentBatchRouteSet = new Set(input.currentBatchRouteIds);
  const plannedGlobalSet = new Set(input.plannedGlobalKeys);
  const plannedBatchSet = new Set(input.plannedBatchKeys);

  let additionalInteractionCaptures = 0;
  let additionalPersonaCaptures = 0;
  let recordingRows = 0;

  const primaryByKey = new Map<string, RouteCaptureResult>();
  const primaryKeyCounts = new Map<string, number>();

  for (const c of input.captures) {
    if (c.routeId === 'INT-WF' || c.state === 'recorded') {
      recordingRows += 1;
      continue;
    }
    if (c.routeId.startsWith('INT-') || c.module === 'Interactions') {
      additionalInteractionCaptures += 1;
      continue;
    }
    if (c.state !== 'default' || !plannedGlobalSet.has(c.captureKey)) {
      additionalPersonaCaptures += 1;
      continue;
    }
    primaryKeyCounts.set(c.captureKey, (primaryKeyCounts.get(c.captureKey) || 0) + 1);
    primaryByKey.set(c.captureKey, c);
  }

  const duplicateKeys = Array.from(primaryKeyCounts.entries())
    .filter(([, count]) => count > 1)
    .map(([k]) => k);
  const duplicateCombinations = duplicateKeys.reduce((acc, k) => acc + ((primaryKeyCounts.get(k) || 1) - 1), 0);

  let passedCombinations = 0;
  let failedCombinations = 0;
  let blockedCombinations = 0;
  let skippedCombinations = 0;
  const testedRouteIds = new Set<string>();

  for (const c of primaryByKey.values()) {
    if (c.outcome === 'passed') {
      passedCombinations += 1;
      testedRouteIds.add(c.routeId);
    } else if (c.outcome === 'failed') {
      failedCombinations += 1;
      testedRouteIds.add(c.routeId);
    } else if (c.outcome === 'blocked') {
      blockedCombinations += 1;
    } else if (c.outcome === 'skipped') {
      skippedCombinations += 1;
    }
  }

  const completedPrimaryCombinations = passedCombinations + failedCombinations + blockedCombinations + skippedCombinations;
  const missingKeys = Array.from(plannedGlobalSet).filter((k) => !primaryByKey.has(k));
  const missingCombinations = missingKeys.length;
  const uniquePrimaryRoutesTested = Array.from(testedRouteIds).filter((id) => selectedRouteSet.has(id)).length;

  return {
    totalManifestRoutes: input.totalManifestRoutes,
    selectedRoutesCount: selectedRouteSet.size,
    currentBatchRoutesCount: currentBatchRouteSet.size,
    plannedGlobalCombinations: plannedGlobalSet.size,
    plannedCurrentBatchCombinations: plannedBatchSet.size,
    completedPrimaryCombinations,
    uniquePrimaryRoutesTested,
    passedCombinations,
    failedCombinations,
    blockedCombinations,
    skippedCombinations,
    missingCombinations,
    duplicateCombinations,
    additionalInteractionCaptures,
    additionalPersonaCaptures,
    recordingRows,
    selectedRouteCoveragePercent: roundPct(uniquePrimaryRoutesTested, selectedRouteSet.size),
    selectedCombinationCoveragePercent: roundPct(completedPrimaryCombinations, plannedGlobalSet.size),
    globalManifestRouteCoveragePercent: roundPct(uniquePrimaryRoutesTested, input.totalManifestRoutes),
    missingKeys,
    duplicateKeys,
    isComplete: missingCombinations === 0 && failedCombinations === 0 && duplicateCombinations === 0 && plannedGlobalSet.size > 0,
  };
}
