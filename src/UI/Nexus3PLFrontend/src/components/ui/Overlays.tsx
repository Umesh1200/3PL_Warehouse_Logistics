import React, { createContext, useCallback, useContext, useRef, useState } from 'react';
import * as RadixDialog from '@radix-ui/react-dialog';
import * as RadixAlertDialog from '@radix-ui/react-alert-dialog';
import * as RadixPopover from '@radix-ui/react-popover';
import * as RadixDropdownMenu from '@radix-ui/react-dropdown-menu';
import * as RadixTooltip from '@radix-ui/react-tooltip';
import { X } from 'lucide-react';
import { Button, IconButton } from './Button';

/* === Tooltip (Radix UI) === */
export const Tooltip: React.FC<{ content: string; children: React.ReactElement }> = ({ content, children }) => (
  <RadixTooltip.Provider delayDuration={200}>
    <RadixTooltip.Root>
      <RadixTooltip.Trigger asChild>{children}</RadixTooltip.Trigger>
      <RadixTooltip.Portal>
        <RadixTooltip.Content sideOffset={6} className="ui-toast" style={{ padding: '5px 8px', fontSize: 'var(--ds-type-badge-size)' }}>
          {content}
        </RadixTooltip.Content>
      </RadixTooltip.Portal>
    </RadixTooltip.Root>
  </RadixTooltip.Provider>
);

/* === Popover (Radix UI — portal, collision handling, Escape, focus restore) === */
export const Popover: React.FC<{ trigger: React.ReactNode; children: React.ReactNode; 'aria-label'?: string }> = ({
  trigger, children, 'aria-label': ariaLabel = 'Popover',
}) => (
  <RadixPopover.Root>
    <RadixPopover.Trigger asChild>{trigger}</RadixPopover.Trigger>
    <RadixPopover.Portal>
      <RadixPopover.Content sideOffset={6} collisionPadding={8} aria-label={ariaLabel} className="ui-pop ui-pop-portal">
        {children}
      </RadixPopover.Content>
    </RadixPopover.Portal>
  </RadixPopover.Root>
);

/* === DropdownMenu (Radix UI — roving tabindex, arrow nav, nested dismissal) === */
export interface MenuItem { id: string; label: string; disabled?: boolean; onSelect: () => void; }
export const DropdownMenu: React.FC<{ triggerLabel: string; items: MenuItem[] }> = ({ triggerLabel, items }) => (
  <RadixDropdownMenu.Root>
    <RadixDropdownMenu.Trigger asChild>
      <Button variant="secondary" aria-haspopup="menu">{triggerLabel}</Button>
    </RadixDropdownMenu.Trigger>
    <RadixDropdownMenu.Portal>
      <RadixDropdownMenu.Content sideOffset={6} collisionPadding={8} className="ui-pop ui-pop-portal">
        {items.map((it) => (
          <RadixDropdownMenu.Item
            key={it.id}
            disabled={it.disabled}
            className="ui-menu-item"
            onSelect={it.onSelect}
          >
            {it.label}
          </RadixDropdownMenu.Item>
        ))}
      </RadixDropdownMenu.Content>
    </RadixDropdownMenu.Portal>
  </RadixDropdownMenu.Root>
);

/* === Modal / Dialog & Drawer / Sheet (Radix UI — focus trap, scroll lock, nested Escape) === */
export interface ModalProps {
  open: boolean;
  onClose: () => void;
  title: string;
  subtitle?: string;
  variant?: 'modal' | 'drawer';
  footer?: React.ReactNode;
  children: React.ReactNode;
}

export const Modal: React.FC<ModalProps> = ({ open, onClose, title, subtitle, variant = 'modal', footer, children }) => {
  const triggerRef = useRef<HTMLElement | null>(null);
  const wasOpenRef = useRef(false);

  React.useEffect(() => {
    if (open && !wasOpenRef.current) {
      triggerRef.current = document.activeElement as HTMLElement | null;
    } else if (!open && wasOpenRef.current) {
      const el = triggerRef.current;
      triggerRef.current = null;
      if (el?.isConnected) requestAnimationFrame(() => el.focus());
    }
    wasOpenRef.current = open;
  }, [open]);

  return (
  <RadixDialog.Root open={open} onOpenChange={(next) => { if (!next) onClose(); }}>
    <RadixDialog.Portal>
      <RadixDialog.Overlay className={`ui-ov-bg ${variant === 'drawer' ? 'is-drawer' : ''}`.trim()}>
        <RadixDialog.Content
          className="ui-ov-panel"
          onCloseAutoFocus={(e) => {
            if (triggerRef.current?.isConnected) {
              e.preventDefault();
              triggerRef.current.focus();
            }
          }}
          onEscapeKeyDown={(e) => {
            const target = e.currentTarget as HTMLElement | null;
            if (target?.querySelector('.ui-cb-pop')) {
              e.preventDefault();
            }
          }}
        >
          <div className="ui-ov-head">
            <div>
              <RadixDialog.Title className="ui-section-title">{title}</RadixDialog.Title>
              {subtitle ? (
                <RadixDialog.Description className="ui-hint">{subtitle}</RadixDialog.Description>
              ) : (
                <RadixDialog.Description className="ds-sr-only">{title}</RadixDialog.Description>
              )}
            </div>
            <RadixDialog.Close asChild>
              <IconButton variant="ghost" size="sm" aria-label="Close dialog" icon={<X size={16} />} />
            </RadixDialog.Close>
          </div>
          <div className="ui-ov-body">{children}</div>
          {footer && <div className="ui-ov-foot">{footer}</div>}
        </RadixDialog.Content>
      </RadixDialog.Overlay>
    </RadixDialog.Portal>
  </RadixDialog.Root>
  );
};

export const Dialog = Modal;
export const Drawer: React.FC<Omit<ModalProps, 'variant'>> = (props) => <Modal {...props} variant="drawer" />;
export const Sheet = Drawer;

/* === ConfirmationDialog (Radix AlertDialog — role="alertdialog") === */
export const ConfirmationDialog: React.FC<{
  open: boolean;
  onCancel: () => void;
  onConfirm: () => void;
  title: string;
  description: string;
  confirmLabel?: string;
  destructive?: boolean;
}> = ({ open, onCancel, onConfirm, title, description, confirmLabel = 'Confirm', destructive = false }) => {
  const triggerRef = useRef<HTMLElement | null>(null);
  const wasOpenRef = useRef(false);

  React.useEffect(() => {
    if (open && !wasOpenRef.current) {
      triggerRef.current = document.activeElement as HTMLElement | null;
    } else if (!open && wasOpenRef.current) {
      const el = triggerRef.current;
      triggerRef.current = null;
      if (el?.isConnected) requestAnimationFrame(() => el.focus());
    }
    wasOpenRef.current = open;
  }, [open]);

  return (
  <RadixAlertDialog.Root open={open} onOpenChange={(next) => { if (!next) onCancel(); }}>
    <RadixAlertDialog.Portal>
      <RadixAlertDialog.Overlay className="ui-ov-bg">
        <RadixAlertDialog.Content
          className="ui-ov-panel"
          onCloseAutoFocus={(e) => {
            if (triggerRef.current?.isConnected) {
              e.preventDefault();
              triggerRef.current.focus();
            }
          }}
        >
          <div className="ui-ov-head">
            <RadixAlertDialog.Title className="ui-section-title">{title}</RadixAlertDialog.Title>
          </div>
          <div className="ui-ov-body">
            <RadixAlertDialog.Description style={{ fontSize: 'var(--ds-type-body-size)', color: 'var(--ds-text-secondary)' }}>
              {description}
            </RadixAlertDialog.Description>
          </div>
          <div className="ui-ov-foot">
            <RadixAlertDialog.Cancel asChild>
              <Button variant="secondary" onClick={onCancel}>Cancel</Button>
            </RadixAlertDialog.Cancel>
            <RadixAlertDialog.Action asChild>
              <Button variant={destructive ? 'danger' : 'primary'} onClick={onConfirm}>{confirmLabel}</Button>
            </RadixAlertDialog.Action>
          </div>
        </RadixAlertDialog.Content>
      </RadixAlertDialog.Overlay>
    </RadixAlertDialog.Portal>
  </RadixAlertDialog.Root>
  );
};

/* === Toast Notifications === */
interface ToastItem { id: number; message: string; }
const ToastCtx = createContext<{ push: (message: string) => void }>({ push: () => {} });

export const ToastProvider: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const [items, setItems] = useState<ToastItem[]>([]);
  const nextId = useRef(1);
  const push = useCallback((message: string) => {
    const id = nextId.current++;
    setItems((prev) => [...prev, { id, message }]);
    setTimeout(() => setItems((prev) => prev.filter((x) => x.id !== id)), 3200);
  }, []);
  return (
    <ToastCtx.Provider value={{ push }}>
      {children}
      <div className="ui-toast-host" aria-live="polite">
        {items.map((t) => <div key={t.id} className="ui-toast" role="status">{t.message}</div>)}
      </div>
    </ToastCtx.Provider>
  );
};

export const useToast = () => useContext(ToastCtx);
