export type FindingSeverity = 'P0' | 'P1' | 'P2' | 'P3';

export type FindingStatus =
  | 'confirmed-defect'
  | 'review-candidate'
  | 'intentional-behavior'
  | 'environment-blocked'
  | 'permission-restricted'
  | 'unsupported-scenario'
  | 'regression'
  | 'resolved';

export type FindingCategory =
  | 'layout'
  | 'overflow'
  | 'text'
  | 'control'
  | 'data-presentation'
  | 'accessibility'
  | 'runtime'
  | 'network'
  | 'route-identity'
  | 'loading'
  | 'visual-diff'
  | 'interaction';

export type CaptureClassification =
  | 'valid-populated'
  | 'valid-empty'
  | 'expected-permission-denied'
  | 'unexpected-permission-denied'
  | 'auth-redirect'
  | 'wrong-page'
  | 'dashboard-fallback'
  | 'wrong-role'
  | 'loading-timeout'
  | 'api-failure'
  | 'environment-failure';

export interface VisualFinding {
  id: string;
  severity: FindingSeverity;
  status: FindingStatus;
  category: FindingCategory;
  routeId: string;
  route: string;
  persona: string;
  viewport: string;
  state: string;
  selector?: string;
  ruleId?: string;
  component?: string;
  description: string;
  evidence?: string;
  reproductionSteps?: string;
  recommendation?: string;
  correlationKey?: string;
}

export interface ComparisonResultSummary {
  status: 'matched' | 'mismatch' | 'missing-baseline' | 'incompatible-environment' | 'skipped';
  diffPixels?: number;
  totalPixels?: number;
  diffRatio?: number;
  expectedPath?: string;
  actualPath?: string;
  diffPath?: string;
  reason?: string;
}

export interface RouteCaptureResult {
  captureKey: string;
  routeId: string;
  route: string;
  name: string;
  module: string;
  persona: string;
  viewport: string;
  state: string;
  classification: CaptureClassification;
  outcome: 'passed' | 'failed' | 'blocked' | 'restricted' | 'skipped';
  // Separate truthful outcome dimensions (P772-F01)
  captureCompleted: boolean;
  pageIdentityVerified: boolean;
  functionalReadinessPassed: boolean;
  accessibilityScanned: boolean;
  accessibilityIncompleteCount: number;
  visualFindingsPresent: boolean;
  securityExpectationPassed: boolean;
  visualAcceptanceStatus: 'not-approved-discovery' | 'candidate' | 'matched' | 'regression' | 'failed';
  screenshotPath?: string;
  recordingPath?: string;
  comparison?: ComparisonResultSummary;
  durationMs: number;
  findingsCount: number;
  axeViolationsCount: number;
  runtimeErrorsCount: number;
}

export interface RunCompatibilityMetadata {
  appSha: string;
  harnessVersion: string;
  browserVersion: string;
  os: string;
  viewportsHash: string;
  baselineVersion: string;
  testDataIdentity: string;
}

export interface VisualQaSummary {
  runId: string;
  executedAt: string;
  appSha: string;
  harnessVersion: string;
  browser: string;
  os: string;
  environment: string;
  mode: 'audit' | 'candidate' | 'strict';
  a11yMode: 'quick' | 'full' | 'off';
  baselineStatus: 'discovery-only-not-approved';
  compatibility: RunCompatibilityMetadata;
  totalManifestRoutes: number;
  selectedRoutesCount: number;
  currentBatchRoutesCount: number;
  plannedGlobalCombinations: number;
  plannedCurrentBatchCombinations: number;
  completedPrimaryCombinations: number;
  passedCombinations: number;
  failedCombinations: number;
  blockedCombinations: number;
  skippedCombinations: number;
  missingCombinations: number;
  duplicateCombinations: number;
  additionalInteractionCaptures: number;
  additionalPersonaCaptures: number;
  recordingRows: number;
  routesTested: number;
  routesBlocked: number;
  routesSkipped: number;
  viewportsTested: number;
  personasTested: number;
  capturesTotal: number;
  capturesPassed: number;
  capturesFailed: number;
  capturesRestricted: number;
  capturesIdentityVerified: number;
  capturesReadinessPassed: number;
  capturesA11yScanned: number;
  capturesA11ySkipped: number;
  capturesSecurityPassed: number;
  interactionsTested: number;
  interactionsPassed: number;
  recordingsCaptured: number;
  screenshotsCaptured: number;
  findingsBySeverity: Record<FindingSeverity, number>;
  groupedDefectsCount: number;
  accessibilityFindingsCount: number;
  accessibilityIncompleteCount: number;
  runtimeErrorsCount: number;
  selectedScopeCoveragePercent: number;
  selectedCombinationCoveragePercent: number;
  globalManifestCoveragePercent: number;
  a11yCoveragePercent: number;
  runComplete: boolean;
}
