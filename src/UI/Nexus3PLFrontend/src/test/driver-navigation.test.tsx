import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import fs from 'node:fs';
import path from 'node:path';
import zlib from 'node:zlib';
import React from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';

// Lightweight Leaflet mock for jsdom component tests (real engine is tested below without mocks).
vi.mock('leaflet/dist/leaflet.css', () => ({}));
vi.mock('leaflet', () => {
  const mkLayer = () => ({
    addTo: vi.fn().mockReturnThis(),
    bindTooltip: vi.fn().mockReturnThis(),
    setLatLng: vi.fn().mockReturnThis(),
    getLatLng: vi.fn(() => ({ lat: 27.707, lng: 85.33 })),
    getBounds: vi.fn(() => ({ pad: vi.fn().mockReturnThis() })),
  });
  const mkMap = () => ({
    createPane: vi.fn(() => ({ style: {} })),
    setView: vi.fn().mockReturnThis(),
    panTo: vi.fn().mockReturnThis(),
    flyTo: vi.fn().mockReturnThis(),
    fitBounds: vi.fn().mockReturnThis(),
    on: vi.fn().mockReturnThis(),
    remove: vi.fn(),
    removeLayer: vi.fn(),
    getZoom: vi.fn(() => 12),
  });
  const api = {
    map: vi.fn(mkMap),
    tileLayer: vi.fn(mkLayer),
    marker: vi.fn(mkLayer),
    circleMarker: vi.fn(mkLayer),
    polyline: vi.fn(mkLayer),
    divIcon: vi.fn((opts) => opts),
    latLngBounds: vi.fn(() => ({ pad: vi.fn().mockReturnThis() })),
  };
  return { default: api, ...api };
});

import {
  buildPlaceIndex,
  computeAStarRoute,
  parseRoadGraphBinary,
  searchPlaces,
} from '../services/mapnav/roadGraphEngine';
import { AuthProvider } from '../context/AuthContext';
import { FacilityProvider } from '../context/FacilityContext';
import { RouterProvider } from '../context/RouterContext';
import { DispatchAndCourierPage } from '../pages/transportation/DispatchAndCourierPage';
import RouteNavigationMap from '../components/outbound/RouteNavigationMap';
import { ProofOfDeliveryModal } from '../components/outbound/ProofOfDeliveryModal';
import { tokenManager } from '../services/apiClient';
import { UserType } from '../types/auth';
import {
  CarrierServiceLevel,
  PackageStatus,
  ShipmentCustodyStatus,
  ShipmentStatus,
  TrackingMilestoneStatus,
} from '../types/outbound';

const KATHMANDU_FACILITY = {
  id: 'fac-ktm-1',
  facilityCode: 'FAC-KTM',
  name: 'Kathmandu Central Hub',
  city: 'Kathmandu',
  timezone: 'Asia/Kathmandu',
  isActive: true,
};

const CHICAGO_FACILITY = {
  id: 'fac-chi-1',
  facilityCode: 'FAC-CHI',
  name: 'Chicago Freight Hub',
  city: 'Chicago',
  timezone: 'America/Chicago',
  isActive: true,
};

const SAMPLE_SHIPMENT = {
  shipmentId: 'shp-nav-1',
  shipmentNumber: 'SHP-NAV-001',
  clientId: 'cli-1',
  clientName: 'Himalayan Freight',
  facilityId: KATHMANDU_FACILITY.id,
  facilityName: KATHMANDU_FACILITY.name,
  carrierCode: 'SIM-LOCAL',
  carrierServiceLevel: CarrierServiceLevel.StandardGround,
  status: ShipmentStatus.Dispatched,
  custodyStatus: ShipmentCustodyStatus.Confirmed,
  deliveryStatus: TrackingMilestoneStatus.OutForDelivery,
  billOfLadingNumber: 'BOL-NAV-001',
  totalPackagesCount: 1,
  deliveredPackagesCount: 0,
  openExceptionsCount: 0,
  totalWeightKg: 5.2,
  version: 1,
  assignedDriverUserId: 'drv-1',
  assignedDriverName: 'Sita Driver',
  assignedDriverEmail: 'sita@nexus3pl.local',
  packages: [
    {
      packageId: 'pkg-nav-1',
      packageNumber: 'PKG-NAV-001',
      trackingNumber: 'TRK-NAV-001',
      carrierCode: 'SIM-LOCAL',
      packageStatus: PackageStatus.Loaded,
      trackingStatus: TrackingMilestoneStatus.OutForDelivery,
      outboundOrderId: 'ord-nav-1',
      orderNumber: 'SO-NAV-001',
      hasActivePod: false,
    },
  ],
};

describe('roadGraphEngine (real N3RG binary & places dataset)', () => {
  const dataDir = path.resolve(process.cwd(), 'public/mapnav/data');
  const rawRoads = zlib.gunzipSync(fs.readFileSync(path.join(dataDir, 'roads.bin.gz')));
  const roadsBuf = rawRoads.buffer.slice(rawRoads.byteOffset, rawRoads.byteOffset + rawRoads.byteLength);
  const roads = parseRoadGraphBinary(roadsBuf);
  const placesJson = JSON.parse(
    zlib.gunzipSync(fs.readFileSync(path.join(dataDir, 'places.json.gz'))).toString('utf8')
  ) as { p: unknown[][] };
  const placeIndex = buildPlaceIndex(placesJson.p);

  it('parses contracted Nepal N3RG road graph accurately', () => {
    expect(roads.nodeCount).toBe(9801);
    expect(roads.edgeCount).toBe(11577);
    expect(roads.names.length).toBeGreaterThan(2300);
  });

  it('computes Ratna Park -> Tribhuvan Airport route with real street names', () => {
    const route = computeAStarRoute(roads, 27.7069, 85.3145, 27.6966, 85.3591);
    expect(route).not.toBeNull();
    expect(route!.distance).toBeGreaterThan(4000);
    expect(route!.distance).toBeLessThan(6500);
    expect(route!.steps.length).toBeGreaterThan(5);
    expect(route!.steps[route!.steps.length - 1].type).toBe('arrive');
  });

  it('computes connected inter-city Kathmandu -> Pokhara highway route fast', () => {
    const route = computeAStarRoute(roads, 27.7069, 85.3145, 28.2096, 83.9856);
    expect(route).not.toBeNull();
    expect(route!.distance / 1000).toBeGreaterThan(180);
    expect(route!.distance / 1000).toBeLessThan(230);
    expect(route!.ms).toBeLessThan(250);
  });

  it('supports bilingual Devanagari + English alias place search', () => {
    expect(searchPlaces(placeIndex, 'Kathmandu')[0]?.name).toBe('काठमाडौं');
    expect(searchPlaces(placeIndex, 'पोखरा')[0]?.name).toBe('पोखरा');
    expect(searchPlaces(placeIndex, 'New Road')[0]?.name).toBe('New Road Gate');
  });
});

describe('Native React RouteNavigationMap & Dispatch integration', () => {
  beforeEach(() => {
    tokenManager.clearSession();
    tokenManager.setTokens('tok-nav', 'ref-nav');
    tokenManager.setActiveFacilityId(KATHMANDU_FACILITY.id);
  });

  afterEach(() => {
    vi.restoreAllMocks();
    tokenManager.clearSession();
  });

  it('renders native React map without iframe and hides notice for Nepal facilities', () => {
    render(
      <RouteNavigationMap
        facility={KATHMANDU_FACILITY}
        shipment={SAMPLE_SHIPMENT}
        availableShipments={[SAMPLE_SHIPMENT]}
        onSelectShipment={vi.fn()}
        canExecuteDelivery
      />
    );
    expect(screen.getByTestId('native-route-map')).toBeTruthy();
    expect(screen.queryByTestId('driver-nav-iframe')).toBeNull();
    expect(screen.queryByTestId('nav-region-notice')).toBeNull();
  });

  it('shows non-Nepal coverage notice for non-Nepal facilities', () => {
    render(
      <RouteNavigationMap
        facility={CHICAGO_FACILITY}
        shipment={null}
        availableShipments={[]}
        onSelectShipment={vi.fn()}
        canExecuteDelivery={false}
      />
    );
    expect(screen.getByTestId('nav-region-notice').textContent).toMatch(/outside Nepal/i);
  });

  it('streams live GPS coordinates directly to React parent via onPositionUpdate', async () => {
    const watchPosition = vi.fn((cb: PositionCallback) => {
      cb({
        coords: {
          latitude: 27.698765,
          longitude: 85.354321,
          accuracy: 8,
          altitude: null,
          altitudeAccuracy: null,
          heading: null,
          speed: null,
          toJSON: () => ({}),
        },
        timestamp: Date.now(),
      } as GeolocationPosition);
      return 77;
    });
    const clearWatch = vi.fn();
    Object.defineProperty(navigator, 'geolocation', {
      configurable: true,
      value: { watchPosition, clearWatch },
    });

    const onPos = vi.fn();
    render(
      <RouteNavigationMap
        facility={KATHMANDU_FACILITY}
        shipment={SAMPLE_SHIPMENT}
        availableShipments={[SAMPLE_SHIPMENT]}
        onSelectShipment={vi.fn()}
        onPositionUpdate={onPos}
        canExecuteDelivery
      />
    );

    fireEvent.click(screen.getByTestId('nav-gps-toggle-btn'));
    await waitFor(() => {
      expect(onPos).toHaveBeenCalledWith({
        lat: 27.698765,
        lng: 85.354321,
        source: 'gps',
      });
    });
    expect(screen.getByTestId('nav-telemetry-pill').textContent).toContain('27.69877, 85.35432 (GPS)');

    fireEvent.click(screen.getByTestId('nav-gps-toggle-btn'));
    expect(clearWatch).toHaveBeenCalledWith(77);
  });

  it('lazily mounts native RouteNavigationMap only when opening Route Map', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input) => {
      const url = String(input);
      if (url.includes('/api/v1/auth/me')) {
        return new Response(
          JSON.stringify({
            userId: 'usr-1',
            email: 'staff@nexus3pl.local',
            userType: UserType.Staff,
            roles: ['Staff'],
            permissions: ['dispatch:view', 'dispatch:manage-runs', 'dispatch:execute-delivery'],
            tenantId: 't-1',
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } }
        );
      }
      if (url.includes('/api/v1/facilities')) {
        return new Response(JSON.stringify([KATHMANDU_FACILITY]), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        });
      }
      if (url.includes('/api/v1/outbound/dispatch/board')) {
        return new Response(
          JSON.stringify({
            items: [SAMPLE_SHIPMENT],
            totalCount: 1,
            pageNumber: 1,
            pageSize: 25,
            totalPages: 1,
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } }
        );
      }
      return new Response(JSON.stringify([]), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      });
    });

    render(
      <AuthProvider>
        <FacilityProvider>
          <RouterProvider initialPath="/app/transportation">
            <DispatchAndCourierPage />
          </RouterProvider>
        </FacilityProvider>
      </AuthProvider>
    );

    const routeMapBtn = await screen.findByTestId('open-route-nav-btn-shp-nav-1');
    expect(screen.queryByTestId('native-route-map')).toBeNull();

    fireEvent.click(routeMapBtn);

    const mapShell = await screen.findByTestId('native-route-map');
    expect(mapShell).toBeTruthy();
    expect((screen.getByTestId('nav-shipment-select') as HTMLSelectElement).value).toBe('shp-nav-1');
  });

  it('prefills ProofOfDeliveryModal latitude and longitude from navigation position', () => {
    render(
      <ProofOfDeliveryModal
        isOpen
        packageId="pkg-nav-1"
        packageNumber="PKG-NAV-001"
        canViewPod={false}
        canExecuteDelivery
        canManageRuns={false}
        isDriver
        initialLatitude={27.701234}
        initialLongitude={85.321234}
        onClose={vi.fn()}
        onCompleted={vi.fn()}
        onFeedback={vi.fn()}
      />
    );

    expect(screen.getByDisplayValue('27.701234')).toBeTruthy();
    expect(screen.getByDisplayValue('85.321234')).toBeTruthy();
  });
});
