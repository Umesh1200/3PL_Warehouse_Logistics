import React from 'react';
import { Toaster, toast } from 'sonner';

/**
 * Single authoritative Nexus3PL toast notification host (Sonner).
 * Mounted once inside App.tsx so every page shares one consistent notification system.
 */
export const NexusToaster: React.FC = () => (
  <Toaster
    position="top-right"
    richColors
    closeButton
    toastOptions={{
      style: {
        fontFamily: 'var(--ds-font-sans, "Inter", "Noto Sans Devanagari", sans-serif)',
        borderRadius: '8px',
        fontSize: '13px',
      },
    }}
  />
);

export { toast };
