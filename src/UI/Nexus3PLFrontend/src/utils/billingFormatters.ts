import { ApiError, AuthExpiredError } from '../services/apiClient';

/**
 * Normalizes backend enum values that may arrive as numeric codes or PascalCase strings.
 */
export function normalizeEnumLabel(
  value: string | number | null | undefined,
  numericMap?: Record<number, string>,
): string {
  if (value === null || value === undefined || value === '') return 'Unknown';
  if (typeof value === 'number' && numericMap && numericMap[value] !== undefined) {
    return numericMap[value];
  }
  return String(value);
}

/**
 * Formats an authoritative monetary amount.
 * Never converts null/undefined to 0.00 — returns explicit unresolved text instead.
 */
export function formatNullableMoney(
  amount: number | null | undefined,
  currency: string = 'USD',
  unresolvedText: string = 'Unresolved',
): string {
  if (amount === null || amount === undefined || Number.isNaN(amount)) {
    return unresolvedText;
  }
  const code = (currency || 'USD').toUpperCase();
  try {
    return new Intl.NumberFormat('en-US', {
      style: 'currency',
      currency: code,
      minimumFractionDigits: 2,
      maximumFractionDigits: 4,
    }).format(amount);
  } catch {
    return `${code} ${amount.toFixed(2)}`;
  }
}

export function formatUtcDate(iso?: string | null): string {
  if (!iso) return '—';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  return d.toISOString().slice(0, 10);
}

export function formatUtcDateTime(iso?: string | null): string {
  if (!iso) return '—';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  return d.toISOString().replace('T', ' ').slice(0, 19) + ' UTC';
}

export function isAbortError(err: unknown): boolean {
  return err instanceof DOMException && err.name === 'AbortError';
}

export function formatBillingApiError(err: unknown): string {
  if (isAbortError(err)) return '';
  if (err instanceof AuthExpiredError) {
    return 'Session expired. Please sign in again.';
  }
  if (err instanceof ApiError) {
    const data = err.data as Record<string, unknown> | undefined;
    const detail = typeof data?.detail === 'string' ? data.detail : '';
    const errors = data?.errors as Record<string, string[]> | undefined;
    const fieldMsgs = errors
      ? Object.entries(errors)
          .flatMap(([k, v]) => v.map((msg) => `${k}: ${msg}`))
          .join(' | ')
      : '';

    if (err.status === 401) {
      return 'Authentication required (401). Please sign in again.';
    }
    if (err.status === 403) {
      return detail || err.message || 'Access denied (403): your current role or facility scope does not permit this operation.';
    }
    if (err.status === 409) {
      return detail || err.message || 'Conflict (409): the record was modified concurrently or violates a uniqueness rule. Refresh before retrying.';
    }
    if (err.status === 422 || err.status === 400) {
      return fieldMsgs || detail || err.message || 'Validation or domain rule rejected the request.';
    }
    return detail || err.message || `Request failed (${err.status}).`;
  }
  if (err instanceof Error) {
    return err.message;
  }
  return 'Unexpected network or server error. Refresh authoritative state before retrying.';
}

export function generateIdempotencyKey(prefix: string): string {
  const rand =
    typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
      ? crypto.randomUUID()
      : `${Date.now()}-${Math.random().toString(36).slice(2, 10)}`;
  return `${prefix}-${rand}`;
}
