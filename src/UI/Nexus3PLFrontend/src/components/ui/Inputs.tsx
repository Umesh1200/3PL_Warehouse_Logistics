import React, { forwardRef, useId, useState } from 'react';
import { Eye, EyeOff, Search, X } from 'lucide-react';

export const FieldLabel: React.FC<{ htmlFor?: string; required?: boolean; children: React.ReactNode }> = ({
  htmlFor, required, children,
}) => (
  <label htmlFor={htmlFor} className="ui-label">
    {children}
    {required && <span className="ui-req" aria-hidden="true">*</span>}
  </label>
);

export const FieldHint: React.FC<{ id?: string; children: React.ReactNode }> = ({ id, children }) => (
  <span id={id} className="ui-hint">{children}</span>
);

export const FieldError: React.FC<{ id?: string; children?: React.ReactNode }> = ({ id, children }) =>
  children ? <span id={id} role="alert" className="ui-err">{children}</span> : null;

export interface FormFieldProps {
  id?: string;
  label: string;
  required?: boolean;
  hint?: string;
  error?: string;
  children: React.ReactNode;
}

export const FormField: React.FC<FormFieldProps> = ({ id, label, required, hint, error, children }) => {
  const autoId = useId();
  const fieldId = id || autoId;
  const descId = error ? `${fieldId}-err` : hint ? `${fieldId}-hint` : undefined;
  let resolvedId = fieldId;

  const control = React.isValidElement<{
    id?: string;
    'aria-describedby'?: string;
    'aria-invalid'?: boolean | 'true' | 'false';
    'aria-required'?: boolean | 'true' | 'false';
  }>(children)
    ? (() => {
        resolvedId = children.props.id || fieldId;
        const mergedDesc = [children.props['aria-describedby'], descId].filter(Boolean).join(' ') || undefined;
        return React.cloneElement(children, {
          id: resolvedId,
          'aria-describedby': mergedDesc,
          'aria-invalid': error ? true : children.props['aria-invalid'],
          'aria-required': required ? true : children.props['aria-required'],
        });
      })()
    : children;

  return (
    <div className="ui-field">
      <FieldLabel htmlFor={resolvedId} required={required}>{label}</FieldLabel>
      {control}
      {error ? <FieldError id={`${fieldId}-err`}>{error}</FieldError> : hint ? <FieldHint id={`${fieldId}-hint`}>{hint}</FieldHint> : null}
    </div>
  );
};

export interface TextInputProps extends React.InputHTMLAttributes<HTMLInputElement> {
  invalid?: boolean;
}

export const TextInput = forwardRef<HTMLInputElement, TextInputProps>(
  ({ invalid, className = '', ...rest }, ref) => (
    <input
      ref={ref}
      aria-invalid={invalid || rest['aria-invalid'] || undefined}
      className={`ui-input ${invalid || rest['aria-invalid'] === true ? 'is-invalid' : ''} ${className}`.trim()}
      {...rest}
    />
  ),
);
TextInput.displayName = 'TextInput';

export interface TextareaProps extends React.TextareaHTMLAttributes<HTMLTextAreaElement> {
  invalid?: boolean;
}

export const Textarea = forwardRef<HTMLTextAreaElement, TextareaProps>(
  ({ invalid, className = '', ...rest }, ref) => (
    <textarea
      ref={ref}
      aria-invalid={invalid || rest['aria-invalid'] || undefined}
      className={`ui-textarea ${invalid || rest['aria-invalid'] === true ? 'is-invalid' : ''} ${className}`.trim()}
      {...rest}
    />
  ),
);
Textarea.displayName = 'Textarea';

export interface SearchInputProps extends Omit<TextInputProps, 'type'> {
  onClear?: () => void;
}

export const SearchInput = forwardRef<HTMLInputElement, SearchInputProps>(
  ({ value, onClear, className = '', ...rest }, ref) => (
    <div className={`ui-input-wrap ${onClear && value ? 'has-right' : ''} ${className}`.trim()}>
      <span className="ui-input-ico" aria-hidden="true"><Search size={14} /></span>
      <TextInput ref={ref} type="search" value={value} {...rest} />
      {onClear && value ? (
        <span className="ui-input-right">
          <button type="button" className="ui-btn ui-btn-ghost ui-btn-icon ui-btn-sm" aria-label="Clear search" onClick={onClear}>
            <X size={13} />
          </button>
        </span>
      ) : null}
    </div>
  ),
);
SearchInput.displayName = 'SearchInput';

export interface NumberValidationResult {
  valid: boolean;
  numericValue: number | null;
  error?: string;
}

const MAX_DECIMAL_DIGITS = 40;
const MAX_DECIMAL_SCALE = 30;
const MAX_SAFE_BIGINT = BigInt(Number.MAX_SAFE_INTEGER);
const MIN_SAFE_BIGINT = BigInt(Number.MIN_SAFE_INTEGER);

interface ExactDecimal {
  intVal: bigint;
  scale: number;
  fracDigits: number;
}

function parseExactDecimal(input: string | number): ExactDecimal | null {
  const s = String(input).trim();
  const m = s.match(/^([+-])?(\d+)(?:\.(\d*))?(?:[eE]([+-]?\d+))?$/);
  if (!m) return null;
  const neg = m[1] === '-';
  const intPart = m[2];
  const fracPart = m[3] || '';
  const exp = m[4] ? Number(m[4]) : 0;
  if (!Number.isInteger(exp) || Math.abs(exp) > MAX_DECIMAL_SCALE) return null;

  const digits = `${intPart}${fracPart}`.replace(/^0+/, '') || '0';
  if (digits.length > MAX_DECIMAL_DIGITS) return null;

  const rawScale = fracPart.length - exp;
  if (Math.abs(rawScale) > MAX_DECIMAL_SCALE) return null;

  let intVal = BigInt(digits);
  let scale = rawScale;
  if (scale < 0) {
    intVal *= 10n ** BigInt(-scale);
    scale = 0;
  }
  const fracDigits = Math.max(0, rawScale);
  // Normalize insignificant trailing decimal zeros so integral values like "9007199254740993.0"
  // collapse to scale === 0 for exact safe-integer enforcement.
  while (scale > 0 && intVal % 10n === 0n) {
    intVal /= 10n;
    scale -= 1;
  }
  if (neg && intVal !== 0n) intVal = -intVal;
  return { intVal, scale, fracDigits };
}

function alignPair(a: ExactDecimal, b: ExactDecimal): [bigint, bigint, number] {
  const scale = Math.max(a.scale, b.scale);
  const av = a.intVal * 10n ** BigInt(scale - a.scale);
  const bv = b.intVal * 10n ** BigInt(scale - b.scale);
  return [av, bv, scale];
}

/**
 * Exact BigInt decimal validator (P776-T01):
 * - Performs ALL range, precision, and step checks in exact integer-scaled BigInt math
 *   BEFORE converting to JavaScript Number.
 * - Rejects unsafe integers (> MAX_SAFE_INTEGER), excessive exponent/scale,
 *   scientific-notation drift, and silent rounding/truncation.
 * - Supports standard decimal strings and scientific notation constraints.
 */
export function validateNumberInput(
  raw: string,
  opts: { min?: number | string; max?: number | string; step?: number | string; precision?: number },
): NumberValidationResult {
  if (raw === '') return { valid: true, numericValue: null };
  if (raw === '-' || raw.endsWith('.')) return { valid: false, numericValue: null, error: 'Incomplete number' };
  if (!/^-?\d+(\.\d+)?$/.test(raw)) return { valid: false, numericValue: null, error: 'Invalid number' };

  const parsed = parseExactDecimal(raw);
  if (!parsed) return { valid: false, numericValue: null, error: 'Unsupported numeric precision or range' };

  if (opts.precision !== undefined && parsed.fracDigits > opts.precision) {
    return { valid: false, numericValue: null, error: `Maximum ${opts.precision} decimal places` };
  }
  if (opts.min !== undefined) {
    const minDec = parseExactDecimal(opts.min);
    if (!minDec) return { valid: false, numericValue: null, error: 'Invalid minimum constraint' };
    const [a, b] = alignPair(parsed, minDec);
    if (a < b) return { valid: false, numericValue: null, error: `Minimum value is ${opts.min}` };
  }
  if (opts.max !== undefined) {
    const maxDec = parseExactDecimal(opts.max);
    if (!maxDec) return { valid: false, numericValue: null, error: 'Invalid maximum constraint' };
    const [a, b] = alignPair(parsed, maxDec);
    if (a > b) return { valid: false, numericValue: null, error: `Maximum value is ${opts.max}` };
  }
  if (opts.step !== undefined) {
    const stepDec = parseExactDecimal(opts.step);
    if (!stepDec || stepDec.intVal <= 0n) return { valid: false, numericValue: null, error: 'Invalid step constraint' };
    const baseDec = opts.min !== undefined ? parseExactDecimal(opts.min) : parseExactDecimal('0');
    if (!baseDec) return { valid: false, numericValue: null, error: 'Invalid step base constraint' };
    const maxScale = Math.max(parsed.scale, baseDec.scale, stepDec.scale);
    const numScaled = parsed.intVal * 10n ** BigInt(maxScale - parsed.scale);
    const baseScaled = baseDec.intVal * 10n ** BigInt(maxScale - baseDec.scale);
    const stepScaled = stepDec.intVal * 10n ** BigInt(maxScale - stepDec.scale);
    if ((numScaled - baseScaled) % stepScaled !== 0n) {
      return { valid: false, numericValue: null, error: `Value must be a multiple of ${opts.step}` };
    }
  }
  if (parsed.scale === 0 && (parsed.intVal > MAX_SAFE_BIGINT || parsed.intVal < MIN_SAFE_BIGINT)) {
    return { valid: false, numericValue: null, error: 'Exceeds safe integer range' };
  }
  const num = Number(raw);
  if (!Number.isFinite(num)) return { valid: false, numericValue: null, error: 'Must be a finite number' };
  // P776-T01-R01: verify exact IEEE-754 round-trip before returning numericValue
  const canonical = parseExactDecimal(String(num));
  if (!canonical) {
    return { valid: false, numericValue: null, error: 'Precision lost during numeric conversion' };
  }
  const [rawAligned, numAligned] = alignPair(parsed, canonical);
  if (rawAligned !== numAligned) {
    return { valid: false, numericValue: null, error: 'Precision lost during numeric conversion' };
  }
  return { valid: true, numericValue: num };
}

export interface NumberInputProps extends Omit<TextInputProps, 'type' | 'onChange' | 'value'> {
  value?: string | number | null;
  onValueChange?: (val: number | null, raw: string, meta?: NumberValidationResult) => void;
  onChange?: React.ChangeEventHandler<HTMLInputElement>;
  precision?: number;
}

export const NumberInput = forwardRef<HTMLInputElement, NumberInputProps>(
  ({ className = '', value, defaultValue, onValueChange, onChange, precision, min, max, step, invalid, ...rest }, ref) => {
    const [internal, setInternal] = useState<string>(defaultValue !== undefined ? String(defaultValue) : '');
    const isControlled = value !== undefined;
    const display = isControlled ? (value === null ? '' : String(value)) : internal;

    const handleChange: React.ChangeEventHandler<HTMLInputElement> = (e) => {
      const raw = e.target.value;
      if (raw !== '' && raw !== '-' && !/^-?\d*(\.\d*)?$/.test(raw)) return;
      if (!isControlled) setInternal(raw);
      onChange?.(e);
      if (onValueChange) {
        const meta = validateNumberInput(raw, { min, max, step, precision });
        onValueChange(meta.valid ? meta.numericValue : null, raw, meta);
      }
    };

    const validation = validateNumberInput(display, { min, max, step, precision });
    const isInvalid = Boolean(invalid || !validation.valid);

    return (
      <TextInput
        ref={ref}
        type="text"
        inputMode="decimal"
        value={display}
        invalid={isInvalid}
        onChange={handleChange}
        className={`ds-tabular ${className}`.trim()}
        {...rest}
      />
    );
  },
);
NumberInput.displayName = 'NumberInput';

export const PasswordInput = forwardRef<HTMLInputElement, Omit<TextInputProps, 'type'>>(
  ({ className = '', ...rest }, ref) => {
    const [visible, setVisible] = useState(false);
    return (
      <div className={`ui-input-wrap has-right ${className}`.trim()}>
        <TextInput ref={ref} type={visible ? 'text' : 'password'} style={{ paddingLeft: 10 }} {...rest} />
        <span className="ui-input-right">
          <button
            type="button"
            className="ui-btn ui-btn-ghost ui-btn-icon ui-btn-sm"
            aria-label={visible ? 'Hide password' : 'Show password'}
            onClick={() => setVisible((v) => !v)}
          >
            {visible ? <EyeOff size={14} /> : <Eye size={14} />}
          </button>
        </span>
      </div>
    );
  },
);
PasswordInput.displayName = 'PasswordInput';

export interface CheckboxProps extends Omit<React.InputHTMLAttributes<HTMLInputElement>, 'type'> {
  label: string;
}

export const Checkbox = forwardRef<HTMLInputElement, CheckboxProps>(
  ({ label, ...rest }, ref) => (
    <label className="ui-check-row">
      <input ref={ref} type="checkbox" {...rest} />
      <span>{label}</span>
    </label>
  ),
);
Checkbox.displayName = 'Checkbox';

export interface RadioOption { value: string; label: string; disabled?: boolean; }
export const RadioGroup: React.FC<{
  name: string;
  value: string;
  onChange: (value: string) => void;
  options: RadioOption[];
  'aria-label'?: string;
}> = ({ name, value, onChange, options, 'aria-label': ariaLabel }) => (
  <div role="radiogroup" aria-label={ariaLabel} style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
    {options.map((opt) => (
      <label key={opt.value} className="ui-check-row">
        <input
          type="radio"
          name={name}
          value={opt.value}
          checked={value === opt.value}
          disabled={opt.disabled}
          onChange={() => onChange(opt.value)}
        />
        <span>{opt.label}</span>
      </label>
    ))}
  </div>
);

export const Switch: React.FC<{
  checked: boolean;
  onChange: (checked: boolean) => void;
  label: string;
  disabled?: boolean;
}> = ({ checked, onChange, label, disabled }) => (
  <div className="ui-check-row">
    <button
      type="button"
      role="switch"
      aria-checked={checked}
      aria-label={label}
      disabled={disabled}
      className="ui-switch"
      onClick={() => onChange(!checked)}
    >
      <span className="ui-switch-thumb" />
    </button>
    <span>{label}</span>
  </div>
);

export interface NativeSelectProps extends React.SelectHTMLAttributes<HTMLSelectElement> {
  invalid?: boolean;
}

/**
 * Styled native <select> aligned to Design System v2 tokens.
 * Preserves native keyboard, mobile picker, and Playwright selectOption() compatibility.
 */
export const NativeSelect = forwardRef<HTMLSelectElement, NativeSelectProps>(
  ({ invalid = false, className = '', ...rest }, ref) => (
    <select
      ref={ref}
      className={`ui-select ${invalid ? 'is-invalid' : ''} ${className}`.trim()}
      {...rest}
    />
  ),
);
NativeSelect.displayName = 'NativeSelect';
