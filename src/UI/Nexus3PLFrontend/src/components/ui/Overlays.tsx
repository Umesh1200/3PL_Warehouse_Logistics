import React, { createContext, useCallback, useContext, useEffect, useId, useRef, useState } from 'react';
import { X } from 'lucide-react';
import { Button, IconButton } from './Button';

/* === Tooltip & Popover & DropdownMenu === */
export const Tooltip: React.FC<{ content: string; children: React.ReactElement<{ title?: string }> }> = ({ content, children }) =>
  React.cloneElement(children, { title: content });

export const Popover: React.FC<{ trigger: React.ReactNode; children: React.ReactNode; 'aria-label'?: string }> = ({
  trigger, children, 'aria-label': ariaLabel = 'Popover',
}) => {
  const [open, setOpen] = useState(false);
  const wrapRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!open) return;
    const onDoc = (e: MouseEvent) => { if (!wrapRef.current?.contains(e.target as Node)) setOpen(false); };
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setOpen(false); };
    document.addEventListener('mousedown', onDoc);
    document.addEventListener('keydown', onKey);
    return () => { document.removeEventListener('mousedown', onDoc); document.removeEventListener('keydown', onKey); };
  }, [open]);
  return (
    <div ref={wrapRef} className="ui-pop-wrap">
      <div onClick={() => setOpen((o) => !o)}>{trigger}</div>
      {open && <div className="ui-pop" role="dialog" aria-label={ariaLabel}>{children}</div>}
    </div>
  );
};

export interface MenuItem { id: string; label: string; disabled?: boolean; onSelect: () => void; }
export const DropdownMenu: React.FC<{ triggerLabel: string; items: MenuItem[] }> = ({ triggerLabel, items }) => {
  const [open, setOpen] = useState(false);
  const wrapRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!open) return;
    const onDoc = (e: MouseEvent) => { if (!wrapRef.current?.contains(e.target as Node)) setOpen(false); };
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setOpen(false); };
    document.addEventListener('mousedown', onDoc);
    document.addEventListener('keydown', onKey);
    return () => { document.removeEventListener('mousedown', onDoc); document.removeEventListener('keydown', onKey); };
  }, [open]);
  return (
    <div ref={wrapRef} className="ui-pop-wrap">
      <Button variant="secondary" aria-haspopup="menu" aria-expanded={open} onClick={() => setOpen((o) => !o)}>{triggerLabel}</Button>
      {open && (
        <div className="ui-pop" role="menu">
          {items.map((it) => (
            <button
              key={it.id}
              type="button"
              role="menuitem"
              disabled={it.disabled}
              className="ui-menu-item"
              onClick={() => { setOpen(false); it.onSelect(); }}
            >
              {it.label}
            </button>
          ))}
        </div>
      )}
    </div>
  );
};

/* === Modal / Dialog & Drawer / Sheet with Escape & Focus Restoration === */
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
  const titleId = useId();
  const panelRef = useRef<HTMLDivElement>(null);
  const lastFocusRef = useRef<HTMLElement | null>(null);

  useEffect(() => {
    if (!open) return;
    lastFocusRef.current = document.activeElement as HTMLElement | null;
    panelRef.current?.focus();
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.preventDefault(); onClose(); } };
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('keydown', onKey);
      lastFocusRef.current?.focus();
    };
  }, [open, onClose]);

  if (!open) return null;
  return (
    <div
      className={`ui-ov-bg ${variant === 'drawer' ? 'is-drawer' : ''}`.trim()}
      onMouseDown={(e) => { if (e.target === e.currentTarget) onClose(); }}
    >
      <div
        ref={panelRef}
        className="ui-ov-panel"
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
      >
        <div className="ui-ov-head">
          <div>
            <h2 id={titleId} className="ui-section-title">{title}</h2>
            {subtitle && <span className="ui-hint">{subtitle}</span>}
          </div>
          <IconButton variant="ghost" size="sm" aria-label="Close dialog" icon={<X size={16} />} onClick={onClose} />
        </div>
        <div className="ui-ov-body">{children}</div>
        {footer && <div className="ui-ov-foot">{footer}</div>}
      </div>
    </div>
  );
};

export const Dialog = Modal;
export const Drawer: React.FC<Omit<ModalProps, 'variant'>> = (props) => <Modal {...props} variant="drawer" />;
export const Sheet = Drawer;

export const ConfirmationDialog: React.FC<{
  open: boolean;
  onCancel: () => void;
  onConfirm: () => void;
  title: string;
  description: string;
  confirmLabel?: string;
  destructive?: boolean;
}> = ({ open, onCancel, onConfirm, title, description, confirmLabel = 'Confirm', destructive = false }) => (
  <Modal
    open={open}
    onClose={onCancel}
    title={title}
    footer={(
      <>
        <Button variant="secondary" onClick={onCancel}>Cancel</Button>
        <Button variant={destructive ? 'danger' : 'primary'} onClick={onConfirm}>{confirmLabel}</Button>
      </>
    )}
  >
    <p style={{ fontSize: 'var(--ds-type-body-size)', color: 'var(--ds-text-secondary)' }}>{description}</p>
  </Modal>
);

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
