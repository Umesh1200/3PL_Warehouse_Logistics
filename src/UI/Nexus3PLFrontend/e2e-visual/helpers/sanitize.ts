/**
 * Central privacy & secret sanitization helpers for Visual QA artifacts.
 * Ensures emails, tokens, JWTs, cookies, auth headers, query strings,
 * and path-embedded secrets never enter JSON, HTML, or AI review outputs.
 */

const EMAIL_RE = /[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}/g;
const JWT_RE = /eyJ[a-zA-Z0-9_-]{8,}\.[a-zA-Z0-9_-]{8,}\.[a-zA-Z0-9_-]{8,}/g;
const BEARER_RE = /Bearer\s+[A-Za-z0-9\-._~+/]+=*/gi;
const AUTH_KV_RE = /(authorization|cookie|set-cookie|password|secret|api[_-]?key|token)\s*[:=]\s*[^\s;,&"']+/gi;
const LONG_TOKEN_SEG_RE = /\/[A-Za-z0-9_-]{24,}(?=\/|$)/g;
const UUID_RE = /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi;

export function sanitizeText(raw: unknown, maxLen = 300): string {
  const s = String(raw ?? '');
  return s
    .replace(BEARER_RE, 'Bearer [REDACTED]')
    .replace(JWT_RE, '[JWT_REDACTED]')
    .replace(AUTH_KV_RE, '$1=[REDACTED]')
    .replace(EMAIL_RE, '[EMAIL_REDACTED]')
    .slice(0, maxLen);
}

export function sanitizeUrl(raw: string): string {
  try {
    const u = new URL(raw);
    const cleanPath = u.pathname
      .replace(UUID_RE, ':id')
      .replace(LONG_TOKEN_SEG_RE, '/:token');
    return `${u.origin}${cleanPath}`;
  } catch {
    return raw
      .split('?')[0]
      .replace(UUID_RE, ':id')
      .replace(LONG_TOKEN_SEG_RE, '/:token')
      .slice(0, 140);
  }
}

export function sanitizeHeaders(headers: Record<string, string> | undefined): Record<string, string> {
  if (!headers) return {};
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(headers)) {
    const lower = k.toLowerCase();
    if (lower.includes('auth') || lower.includes('cookie') || lower.includes('token') || lower.includes('secret') || lower.includes('key')) {
      out[k] = '[REDACTED]';
    } else {
      out[k] = sanitizeText(v, 120);
    }
  }
  return out;
}

/** Stable short hash for non-colliding finding identifiers & correlation keys. */
export function stableShortHash(input: string): string {
  let h = 2166136261;
  for (let i = 0; i < input.length; i++) {
    h ^= input.charCodeAt(i);
    h = Math.imul(h, 16777619);
  }
  return (h >>> 0).toString(16).padStart(8, '0');
}
