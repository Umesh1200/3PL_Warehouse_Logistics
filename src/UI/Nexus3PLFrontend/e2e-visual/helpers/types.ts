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
  | 'loading';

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
}

export interface RouteCaptureResult {
  routeId: string;
  route: string;
  name: string;
  module: string;
  persona: string;
  viewport: string;
  state: string;
  outcome: 'passed' | 'failed' | 'blocked' | 'restricted' | 'skipped';
  screenshotPath?: string;
  durationMs: number;
  pageIdentityMatched: boolean;
  findingsCount: number;
  axeViolationsCount: number;
  runtimeErrorsCount: number;
}

export interface VisualQaSummary {
  runId: string;
  executedAt: string;
  appSha: string;
  browser: string;
  os: string;
  environment: string;
  mode: 'audit' | 'strict';
  baselineStatus: 'discovery-only-not-approved';
  totalManifestRoutes: number;
  routesTested: number;
  routesBlocked: number;
  routesSkipped: number;
  viewportsTested: number;
  personasTested: number;
  capturesTotal: number;
  capturesPassed: number;
  capturesFailed: number;
  capturesRestricted: number;
  screenshotsCaptured: number;
  findingsBySeverity: Record<FindingSeverity, number>;
  accessibilityFindingsCount: number;
  runtimeErrorsCount: number;
  coveragePercent: number;
}
