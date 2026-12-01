import { SchemaCondition, SchemaConditionClause } from '../types/schema';

const ALLOWED_OPERATORS = new Set([
  'eq',
  'neq',
  'in',
  'notIn',
  'isNull',
  'isNotNull',
  'gt',
  'gte',
  'lt',
  'lte',
  'truthy',
  'falsy',
]);

function normalizeComparable(val: unknown): unknown {
  if (val === '') return null;
  if (typeof val === 'boolean' || typeof val === 'number') return val;
  if (val === null || val === undefined) return null;
  return String(val);
}

function evaluateClause(clause: SchemaConditionClause, data: Record<string, any>): boolean {
  const op = clause.operator;
  if (!op || !ALLOWED_OPERATORS.has(op)) {
    // Fail closed on unknown condition operators — never execute arbitrary expressions
    return false;
  }

  const rawFieldVal = data ? data[clause.field] : undefined;
  const isEmpty = rawFieldVal === undefined || rawFieldVal === null || rawFieldVal === '';

  switch (op) {
    case 'isNull':
      return isEmpty;
    case 'isNotNull':
      return !isEmpty;
    case 'truthy':
      return Boolean(rawFieldVal);
    case 'falsy':
      return !rawFieldVal;
    case 'eq': {
      if (typeof clause.value === 'boolean') {
        return Boolean(rawFieldVal) === clause.value;
      }
      return String(normalizeComparable(rawFieldVal)).toLowerCase() === String(normalizeComparable(clause.value)).toLowerCase();
    }
    case 'neq': {
      if (typeof clause.value === 'boolean') {
        return Boolean(rawFieldVal) !== clause.value;
      }
      return String(normalizeComparable(rawFieldVal)).toLowerCase() !== String(normalizeComparable(clause.value)).toLowerCase();
    }
    case 'in': {
      if (!Array.isArray(clause.values)) return false;
      const lhs = String(normalizeComparable(rawFieldVal)).toLowerCase();
      return clause.values.some((v) => String(normalizeComparable(v)).toLowerCase() === lhs);
    }
    case 'notIn': {
      if (!Array.isArray(clause.values)) return false;
      const lhs = String(normalizeComparable(rawFieldVal)).toLowerCase();
      return !clause.values.some((v) => String(normalizeComparable(v)).toLowerCase() === lhs);
    }
    case 'gt':
      return !isEmpty && Number(rawFieldVal) > Number(clause.value);
    case 'gte':
      return !isEmpty && Number(rawFieldVal) >= Number(clause.value);
    case 'lt':
      return !isEmpty && Number(rawFieldVal) < Number(clause.value);
    case 'lte':
      return !isEmpty && Number(rawFieldVal) <= Number(clause.value);
    default:
      return false;
  }
}

/**
 * Finite declarative condition evaluator for VisibleWhen, ReadOnlyWhen, WorkflowCondition, and DisabledWhen.
 * Zero eval() or dynamic expression parsing; unknown operators fail closed (false).
 */
export function evaluateSchemaCondition(
  condition: SchemaCondition | undefined | null,
  data: Record<string, any>
): boolean {
  if (!condition) return true;

  let hasAnyCheck = false;

  if (condition.field || condition.operator) {
    hasAnyCheck = true;
    if (
      !evaluateClause(
        {
          field: condition.field || '',
          operator: condition.operator || '',
          value: condition.value,
          values: condition.values,
        },
        data
      )
    ) {
      return false;
    }
  }

  if (Array.isArray(condition.all) && condition.all.length > 0) {
    hasAnyCheck = true;
    if (!condition.all.every((c) => evaluateClause(c, data))) {
      return false;
    }
  }

  if (Array.isArray(condition.any) && condition.any.length > 0) {
    hasAnyCheck = true;
    if (!condition.any.some((c) => evaluateClause(c, data))) {
      return false;
    }
  }

  return hasAnyCheck ? true : false;
}
