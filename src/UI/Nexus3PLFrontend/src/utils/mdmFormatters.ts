/**
 * Pure presentation formatters for Master Data & Administration (Phase 7.7.9).
 * Resolves VQA-011 (raw UUID hierarchy paths), VQA-015 (double-plus "+ + New" labels),
 * and VQA-018 (copy hygiene without mutating backend payloads).
 */

const HYPHENATED_UUID_RE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const COMPACT_UUID_RE = /^[0-9a-f]{32}$/i;

export function normalizeUuidKey(value: string): string {
  return value.trim().toLowerCase().replace(/-/g, '');
}

export function isUuidSegment(segment: string): boolean {
  const trimmed = segment.trim();
  return HYPHENATED_UUID_RE.test(trimmed) || COMPACT_UUID_RE.test(trimmed);
}

/**
 * Strips leading '+' and whitespace so pairing a Plus icon with schema labels
 * like "+ New Location" never renders "+ + New Location" (VQA-015).
 */
export function stripLeadingPlus(label: string | null | undefined): string {
  if (!label) return '';
  return label.replace(/^\s*\++\s*/, '').trim();
}

/**
 * Cleans known presentation copy typos from backend metadata descriptions (VQA-018)
 * without mutating backend responses or data values.
 */
export function sanitizeDisplayCopy(text: string | null | undefined): string {
  if (!text) return '';
  return text
    .replace(/Draft-to-VerifiedApproved/g, 'Draft to Verified & Approved')
    .replace(/\bFullfillment\b/g, 'Fulfillment');
}

export interface FormattedHierarchyPath {
  segments: string[];
  fullRaw: string;
  wasUuidNormalized: boolean;
}

function getHumanNodeCode(record: Record<string, any> | null | undefined): string | null {
  if (!record) return null;
  const candidate = record.locationCode || record.code || record.locationName || record.name;
  if (typeof candidate === 'string' && candidate.trim().length > 0) {
    return candidate.trim();
  }
  return null;
}

/**
 * Converts a raw materialized hierarchy path (which may contain raw UUIDs such as
 * "/72c0588b-1a2b-4c3d-8e9f-0123456789ab/..." or compact 32-hex segments) into clean,
 * human-readable breadcrumb segments while preserving the raw string for title tooltips (VQA-011).
 */
export function formatHierarchyPath(
  rawPath: string,
  currentItem: Record<string, any> | null | undefined,
  allItems: Record<string, any>[] = []
): FormattedHierarchyPath {
  const fullRaw = rawPath.trim();
  const rawSegments = fullRaw
    .split('/')
    .map((s) => s.trim())
    .filter((s) => s.length > 0);

  if (rawSegments.length === 0) {
    return { segments: [], fullRaw, wasUuidNormalized: false };
  }

  const idToLabel = new Map<string, string>();
  const registerRecord = (rec: Record<string, any> | null | undefined) => {
    if (!rec) return;
    const label = getHumanNodeCode(rec);
    if (!label) return;
    if (typeof rec.id === 'string' || typeof rec.id === 'number') {
      idToLabel.set(normalizeUuidKey(String(rec.id)), label);
    }
  };

  for (const row of allItems) {
    registerRecord(row);
  }
  registerRecord(currentItem);

  let wasUuidNormalized = false;
  const segments = rawSegments.map((seg, idx) => {
    if (!isUuidSegment(seg)) {
      return seg;
    }

    wasUuidNormalized = true;
    const key = normalizeUuidKey(seg);
    const mapped = idToLabel.get(key);
    if (mapped) {
      return mapped;
    }

    const isLast = idx === rawSegments.length - 1;
    if (isLast) {
      const selfLabel = getHumanNodeCode(currentItem);
      if (selfLabel) return selfLabel;
    }

    if (idx === 0 && typeof currentItem?.aisleCode === 'string' && currentItem.aisleCode.trim()) {
      return currentItem.aisleCode.trim();
    }
    if (idx === 1 && typeof currentItem?.rackCode === 'string' && currentItem.rackCode.trim()) {
      return currentItem.rackCode.trim();
    }

    return `L${idx + 1}`;
  });

  return { segments, fullRaw, wasUuidNormalized };
}
