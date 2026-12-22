import React, { useEffect, useMemo, useRef, useState } from 'react';
import { Search, X } from 'lucide-react';
import { Modal } from '../ui';
import { AppIcon } from '../common/AppIcon';
import { FlattenedNavItem } from './navigation';

export interface CommandPaletteProps {
  open: boolean;
  onClose: () => void;
  items: FlattenedNavItem[];
  onNavigate: (path: string) => void;
}

export const CommandPalette: React.FC<CommandPaletteProps> = ({ open, onClose, items, onNavigate }) => {
  const [query, setQuery] = useState('');
  const [activeIdx, setActiveIdx] = useState(0);
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (open) {
      setQuery('');
      setActiveIdx(0);
      requestAnimationFrame(() => inputRef.current?.focus());
    }
  }, [open]);

  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase();
    if (!q) return items;
    return items.filter(
      (i) =>
        i.label.toLowerCase().includes(q) ||
        i.sectionTitle.toLowerCase().includes(q) ||
        i.path.toLowerCase().includes(q),
    );
  }, [items, query]);

  useEffect(() => {
    setActiveIdx(0);
  }, [query]);

  useEffect(() => {
    if (!open) return;
    const el = document.getElementById(`cmd-opt-${activeIdx}`);
    if (typeof el?.scrollIntoView === 'function') {
      el.scrollIntoView({ block: 'nearest' });
    }
  }, [open, activeIdx]);

  const handleKeyDown = (e: React.KeyboardEvent) => {
    if (e.key === 'ArrowDown') {
      e.preventDefault();
      if (filtered.length) setActiveIdx((p) => (p + 1) % filtered.length);
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      if (filtered.length) setActiveIdx((p) => (p - 1 + filtered.length) % filtered.length);
    } else if (e.key === 'Home') {
      e.preventDefault();
      setActiveIdx(0);
    } else if (e.key === 'End') {
      e.preventDefault();
      if (filtered.length) setActiveIdx(filtered.length - 1);
    } else if (e.key === 'Enter' && filtered[activeIdx]) {
      e.preventDefault();
      const target = filtered[activeIdx].path;
      onClose();
      onNavigate(target);
    }
  };

  let lastGroup = '';

  return (
    <Modal
      open={open}
      onClose={onClose}
      title="Command palette"
      subtitle="Jump to any authorized page (Ctrl+K / Cmd+K)"
    >
      <div className="n3-nav-search" onKeyDown={handleKeyDown}>
        <span className="n3-nav-search-ico" aria-hidden="true">
          <Search size={14} />
        </span>
        <input
          ref={inputRef}
          type="text"
          aria-label="Search navigation commands"
          aria-controls="cmd-listbox"
          aria-activedescendant={filtered[activeIdx] ? `cmd-opt-${activeIdx}` : undefined}
          placeholder="Search pages, modules, or routes…"
          className="ui-input"
          style={{ paddingLeft: 32, paddingRight: 32 }}
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          data-testid="command-palette-input"
        />
        {query && (
          <button
            type="button"
            className="n3-nav-search-clear"
            aria-label="Clear command search"
            onClick={() => {
              setQuery('');
              inputRef.current?.focus();
            }}
          >
            <X size={14} />
          </button>
        )}
      </div>

      <div id="cmd-listbox" className="n3-cmd-list" role="listbox" aria-label="Authorized navigation routes">
        {filtered.length === 0 ? (
          <div className="n3-nav-empty" style={{ color: '#667085', padding: '24px 8px' }}>
            No authorized routes match “{query}”.
          </div>
        ) : (
          filtered.map((item, idx) => {
            const showGroup = item.sectionTitle !== lastGroup;
            lastGroup = item.sectionTitle;
            return (
              <React.Fragment key={item.path}>
                {showGroup && <div className="n3-cmd-group">{item.sectionTitle}</div>}
                <button
                  id={`cmd-opt-${idx}`}
                  type="button"
                  role="option"
                  aria-selected={idx === activeIdx}
                  className={`n3-cmd-item ${idx === activeIdx ? 'is-active' : ''}`}
                  onMouseEnter={() => setActiveIdx(idx)}
                  onClick={() => {
                    onClose();
                    onNavigate(item.path);
                  }}
                >
                  <AppIcon name={item.icon} size="sm" />
                  <span>{item.label}</span>
                  <span className="n3-cmd-path">{item.path}</span>
                </button>
              </React.Fragment>
            );
          })
        )}
      </div>
    </Modal>
  );
};
