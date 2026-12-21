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
  const control = React.isValidElement<{ id?: string; 'aria-describedby'?: string }>(children)
    ? React.cloneElement(children, {
        id: children.props.id || fieldId,
        ...(error ? { 'aria-describedby': `${fieldId}-err` } : hint ? { 'aria-describedby': `${fieldId}-hint` } : {}),
      })
    : children;
  const resolvedId = React.isValidElement<{ id?: string }>(children) && children.props.id ? children.props.id : fieldId;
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
      aria-invalid={invalid || undefined}
      className={`ui-input ${invalid ? 'is-invalid' : ''} ${className}`.trim()}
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
      aria-invalid={invalid || undefined}
      className={`ui-textarea ${invalid ? 'is-invalid' : ''} ${className}`.trim()}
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

export const NumberInput = forwardRef<HTMLInputElement, Omit<TextInputProps, 'type'>>(
  ({ className = '', ...rest }, ref) => (
    <TextInput ref={ref} type="number" inputMode="decimal" className={`ds-tabular ${className}`.trim()} {...rest} />
  ),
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
