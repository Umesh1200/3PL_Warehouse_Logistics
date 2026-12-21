import React, { forwardRef } from 'react';
import { Loader2 } from 'lucide-react';

export type ButtonVariant = 'primary' | 'secondary' | 'ghost' | 'danger';
export type ButtonSize = 'sm' | 'md' | 'lg';

export interface ButtonProps extends React.ButtonHTMLAttributes<HTMLButtonElement> {
  variant?: ButtonVariant;
  size?: ButtonSize;
  loading?: boolean;
  leftIcon?: React.ReactNode;
  rightIcon?: React.ReactNode;
}

export const Button = forwardRef<HTMLButtonElement, ButtonProps>(
  ({ variant = 'secondary', size = 'md', loading = false, leftIcon, rightIcon, disabled, className = '', children, type = 'button', ...rest }, ref) => (
    <button
      ref={ref}
      type={type}
      disabled={disabled || loading}
      aria-busy={loading || undefined}
      className={`ui-btn ui-btn-${variant} ${size !== 'md' ? `ui-btn-${size}` : ''} ${className}`.trim()}
      {...rest}
    >
      {loading ? <Loader2 size={14} className="ui-spinner" aria-hidden="true" /> : leftIcon}
      {children}
      {!loading && rightIcon}
    </button>
  ),
);
Button.displayName = 'Button';

export interface IconButtonProps extends Omit<ButtonProps, 'children' | 'leftIcon' | 'rightIcon'> {
  'aria-label': string;
  icon: React.ReactNode;
}

export const IconButton = forwardRef<HTMLButtonElement, IconButtonProps>(
  ({ icon, className = '', ...rest }, ref) => (
    <Button ref={ref} className={`ui-btn-icon ${className}`.trim()} {...rest}>
      {icon}
    </Button>
  ),
);
IconButton.displayName = 'IconButton';

export const ButtonGroup: React.FC<{ children: React.ReactNode; 'aria-label'?: string; className?: string }> = ({
  children,
  'aria-label': ariaLabel,
  className = '',
}) => (
  <div className={`ui-btn-group ${className}`.trim()} role="group" aria-label={ariaLabel}>
    {children}
  </div>
);
