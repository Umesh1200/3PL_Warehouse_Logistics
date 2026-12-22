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

/**
 * Exact decimal-safe validator (P776-R04): avoids IEEE-754 drift (e.g. 0.3 % 0.1),
 * rejects excess precision, out-of-range, non-finite, and step violations without
 * silently rounding or converting empty string to 0.
 */
export function validateNumberInput(
  raw: string,
  opts: { min?: number | string; max?: number | string; step?: number | string; precision?: number },
): NumberValidationResult {
  if (raw === '') return { valid: true, numericValue: null };
  if (raw === '-' || raw.endsWith('.')) return { valid: false, numericValue: null, error: 'Incomplete number' };
  if (!/^-?\d+(\.\d+)?$/.test(raw)) return { valid: false, numericValue: null, error: 'Invalid number' };

  const num = Number(raw);
  if (!Number.isFinite(num)) return { valid: false, numericValue: null, error: 'Must be a finite number' };

  const decPart = raw.includes('.') ? raw.split('.')[1] : '';
  if (opts.precision !== undefined && decPart.length > opts.precision) {
    return { valid: false, numericValue: null, error: `Maximum ${opts.precision} decimal places` };
  }
  if (opts.min !== undefined && num < Number(opts.min)) {
    return { valid: false, numericValue: null, error: `Minimum value is ${opts.min}` };
  }
  if (opts.max !== undefined && num > Number(opts.max)) {
    return { valid: false, numericValue: null, error: `Maximum value is ${opts.max}` };
  }
  if (opts.step !== undefined) {
    const stepStr = String(opts.step);
    const stepNum = Number(opts.step);
    if (Number.isFinite(stepNum) && stepNum > 0) {
      const base = opts.min !== undefined ? Number(opts.min) : 0;
      const stepDec = stepStr.includes('.') ? stepStr.split('.')[1].length : 0;
      const baseStr = String(base);
      const baseDec = baseStr.includes('.') ? baseStr.split('.')[1].length : 0;
      const scale = Math.pow(10, Math.max(decPart.length, stepDec, baseDec));
      const scaledDiff = Math.round((num - base) * scale);
      const scaledStep = Math.round(stepNum * scale);
      if (scaledStep > 0 && scaledDiff % scaledStep !== 0) {
        return { valid: false, numericValue: null, error: `Value must be a multiple of ${opts.step}` };
      }
    }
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
