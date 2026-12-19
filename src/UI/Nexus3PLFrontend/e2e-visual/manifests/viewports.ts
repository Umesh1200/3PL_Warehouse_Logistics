export type ViewportId =
  | 'desktop-fullhd'
  | 'desktop-standard'
  | 'laptop'
  | 'tablet-landscape'
  | 'tablet-portrait'
  | 'mobile-standard'
  | 'mobile-small'
  | 'warehouse-handheld';

export interface ViewportProfile {
  id: ViewportId;
  label: string;
  width: number;
  height: number;
  deviceScaleFactor: number;
  isMobile: boolean;
  hasTouch: boolean;
  orientation: 'landscape' | 'portrait';
  category: 'desktop' | 'tablet' | 'mobile';
}

export const VIEWPORT_PROFILES: ReadonlyArray<ViewportProfile> = [
  {
    id: 'desktop-fullhd',
    label: 'Desktop Full HD (1920×1080)',
    width: 1920,
    height: 1080,
    deviceScaleFactor: 1,
    isMobile: false,
    hasTouch: false,
    orientation: 'landscape',
    category: 'desktop',
  },
  {
    id: 'desktop-standard',
    label: 'Desktop Standard (1440×900)',
    width: 1440,
    height: 900,
    deviceScaleFactor: 1,
    isMobile: false,
    hasTouch: false,
    orientation: 'landscape',
    category: 'desktop',
  },
  {
    id: 'laptop',
    label: 'Laptop (1366×768)',
    width: 1366,
    height: 768,
    deviceScaleFactor: 1,
    isMobile: false,
    hasTouch: false,
    orientation: 'landscape',
    category: 'desktop',
  },
  {
    id: 'tablet-landscape',
    label: 'Tablet Landscape (1024×768)',
    width: 1024,
    height: 768,
    deviceScaleFactor: 1,
    isMobile: false,
    hasTouch: true,
    orientation: 'landscape',
    category: 'tablet',
  },
  {
    id: 'tablet-portrait',
    label: 'Tablet Portrait (768×1024)',
    width: 768,
    height: 1024,
    deviceScaleFactor: 1,
    isMobile: true,
    hasTouch: true,
    orientation: 'portrait',
    category: 'tablet',
  },
  {
    id: 'mobile-standard',
    label: 'Mobile Standard (390×844)',
    width: 390,
    height: 844,
    deviceScaleFactor: 2,
    isMobile: true,
    hasTouch: true,
    orientation: 'portrait',
    category: 'mobile',
  },
  {
    id: 'mobile-small',
    label: 'Mobile Small (360×800)',
    width: 360,
    height: 800,
    deviceScaleFactor: 2,
    isMobile: true,
    hasTouch: true,
    orientation: 'portrait',
    category: 'mobile',
  },
  {
    id: 'warehouse-handheld',
    label: 'Warehouse Handheld (360×640)',
    width: 360,
    height: 640,
    deviceScaleFactor: 2,
    isMobile: true,
    hasTouch: true,
    orientation: 'portrait',
    category: 'mobile',
  },
];

export function selectViewports(modeOrIds?: string): ReadonlyArray<ViewportProfile> {
  if (!modeOrIds || modeOrIds === 'all' || modeOrIds === 'full') return VIEWPORT_PROFILES;
  if (modeOrIds === 'desktop') return VIEWPORT_PROFILES.filter((v) => v.category === 'desktop');
  if (modeOrIds === 'mobile') return VIEWPORT_PROFILES.filter((v) => v.category === 'mobile' || v.category === 'tablet');
  if (modeOrIds === 'smoke') {
    return VIEWPORT_PROFILES.filter((v) => v.id === 'desktop-standard' || v.id === 'mobile-standard');
  }
  const wanted = new Set(modeOrIds.split(',').map((s) => s.trim()));
  const matched = VIEWPORT_PROFILES.filter((v) => wanted.has(v.id));
  return matched.length > 0 ? matched : VIEWPORT_PROFILES;
}
