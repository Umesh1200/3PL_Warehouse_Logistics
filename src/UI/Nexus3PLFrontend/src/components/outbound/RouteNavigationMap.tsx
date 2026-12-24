import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import L from 'leaflet';
import 'leaflet/dist/leaflet.css';
import {
  ArrowUp,
  CornerUpLeft,
  CornerUpRight,
  Crosshair,
  LocateFixed,
  MapPin,
  Maximize2,
  Navigation,
  Pause,
  Play,
  SlidersHorizontal,
  X,
} from 'lucide-react';
import { FacilityDto } from '../../types/auth';
import { DispatchBoardShipmentDto, TrackingMilestoneStatus } from '../../types/outbound';
import {
  ComputedRoute,
  NavEngineBundle,
  PlaceRecord,
  RouteStep,
  computeAStarRoute,
  formatDistanceKm,
  formatEtaMinutes,
  formatTurnDistance,
  haversineMeters,
  loadMapNavData,
  nearestPlaceName,
  resolveFacilityHub,
  searchPlaces,
} from '../../services/mapnav/roadGraphEngine';
import { Alert, Badge, Button, IconButton, Spinner } from '../ui';
import '../../styles/driver-nav.css';

export interface NavPositionUpdate {
  lat: number;
  lng: number;
  source: 'gps' | 'simulated';
}

export interface RouteNavigationMapProps {
  facility: FacilityDto | null;
  shipment: DispatchBoardShipmentDto | null;
  availableShipments: DispatchBoardShipmentDto[];
  onSelectShipment: (shipment: DispatchBoardShipmentDto | null) => void;
  onPositionUpdate?: (pos: NavPositionUpdate) => void;
  onQuickPod?: (pkg: { packageId: string; packageNumber: string }) => void;
  canExecuteDelivery: boolean;
}

interface RoutePoint {
  lat: number;
  lng: number;
  label: string;
}

interface RouteSegment {
  index: number;
  a: [number, number];
  b: [number, number];
  dist: number;
  start: number;
  end: number;
}

type PickMode = 'start' | 'end' | null;

const StepIcon: React.FC<{ type: RouteStep['type']; size?: number }> = ({ type, size = 18 }) => {
  if (type === 'turn-left') return <CornerUpLeft size={size} aria-hidden="true" />;
  if (type === 'turn-right') return <CornerUpRight size={size} aria-hidden="true" />;
  if (type === 'arrive') return <MapPin size={size} aria-hidden="true" />;
  return <ArrowUp size={size} aria-hidden="true" />;
};

const RouteNavigationMap: React.FC<RouteNavigationMapProps> = ({
  facility,
  shipment,
  availableShipments,
  onSelectShipment,
  onPositionUpdate,
  onQuickPod,
  canExecuteDelivery,
}) => {
  const mapElRef = useRef<HTMLDivElement | null>(null);
  const mapRef = useRef<L.Map | null>(null);
  const startMarkerRef = useRef<L.Marker | null>(null);
  const endMarkerRef = useRef<L.Marker | null>(null);
  const gpsMarkerRef = useRef<L.Marker | null>(null);
  const routeCasingRef = useRef<L.Polyline | null>(null);
  const routeLineRef = useRef<L.Polyline | null>(null);
  const courierMarkerRef = useRef<L.CircleMarker | null>(null);

  const navFrameRef = useRef<number | null>(null);
  const navStateRef = useRef<{ distance: number; speedMps: number; lastTs: number } | null>(null);
  const lastReportTsRef = useRef<number>(0);
  const gpsWatchRef = useRef<number | null>(null);
  const followCameraRef = useRef<boolean>(true);
  const pickModeRef = useRef<PickMode>(null);
  const pickBothRef = useRef<boolean>(false);
  const engineRef = useRef<NavEngineBundle | null>(null);
  const onPositionRef = useRef(onPositionUpdate);
  onPositionRef.current = onPositionUpdate;

  const { hub, isNepal } = useMemo(() => resolveFacilityHub(facility), [facility]);

  const [engineBundle, setEngineBundle] = useState<NavEngineBundle | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [drawerTab, setDrawerTab] = useState<'setup' | 'steps'>('setup');

  const [startPt, setStartPt] = useState<RoutePoint>({
    lat: hub.lat,
    lng: hub.lng,
    label: facility?.name ? `${facility.name} (Origin)` : hub.label,
  });
  const [endPt, setEndPt] = useState<RoutePoint | null>(null);

  const [startQuery, setStartQuery] = useState('');
  const [endQuery, setEndQuery] = useState('');
  const [startResults, setStartResults] = useState<PlaceRecord[]>([]);
  const [endResults, setEndResults] = useState<PlaceRecord[]>([]);
  const [startActiveIdx, setStartActiveIdx] = useState(-1);
  const [endActiveIdx, setEndActiveIdx] = useState(-1);

  const [pickMode, setPickModeState] = useState<PickMode>(null);
  const [speedKmh, setSpeedKmh] = useState(30);
  const [followCamera, setFollowCamera] = useState(true);
  const [useGps, setUseGps] = useState(false);
  const [gpsError, setGpsError] = useState<string | null>(null);
  const [lastPos, setLastPos] = useState<NavPositionUpdate | null>(null);

  const [route, setRoute] = useState<ComputedRoute | null>(null);
  const [routeStage, setRouteStage] = useState('Ready');
  const [activeStepIdx, setActiveStepIdx] = useState(0);
  const [isSimulating, setIsSimulating] = useState(false);
  const [travelledMeters, setTravelledMeters] = useState(0);

  const routeSegments = useMemo<RouteSegment[]>(() => {
    if (!route || route.coords.length < 2) return [];
    const segs: RouteSegment[] = [];
    let total = 0;
    for (let i = 1; i < route.coords.length; i++) {
      const a = route.coords[i - 1];
      const b = route.coords[i];
      const d = haversineMeters(a[0], a[1], b[0], b[1]);
      segs.push({ index: i, a, b, dist: d, start: total, end: total + d });
      total += d;
    }
    return segs;
  }, [route]);

  const pendingPodPackage = useMemo(() => {
    if (!shipment) return null;
    return (
      shipment.packages.find(
        (p) => !p.hasActivePod && p.trackingStatus !== TrackingMilestoneStatus.Delivered
      ) ||
      shipment.packages[0] ||
      null
    );
  }, [shipment]);

  useEffect(() => {
    followCameraRef.current = followCamera;
  }, [followCamera]);

  const setPickMode = useCallback((mode: PickMode, pickBoth = false) => {
    pickModeRef.current = mode;
    pickBothRef.current = pickBoth;
    setPickModeState(mode);
  }, []);

  const stopSimulation = useCallback((preserve = true) => {
    if (navFrameRef.current !== null) {
      cancelAnimationFrame(navFrameRef.current);
      navFrameRef.current = null;
    }
    if (preserve && navStateRef.current) {
      setTravelledMeters(navStateRef.current.distance);
    }
    navStateRef.current = null;
    setIsSimulating(false);
  }, []);

  const emitPosition = useCallback((pos: NavPositionUpdate, throttle = false) => {
    const now = Date.now();
    if (throttle && now - lastReportTsRef.current < 650) return;
    lastReportTsRef.current = now;
    setLastPos(pos);
    onPositionRef.current?.(pos);
  }, []);

  const clearRouteLayers = useCallback(() => {
    const map = mapRef.current;
    if (!map) return;
    if (routeCasingRef.current) {
      map.removeLayer(routeCasingRef.current);
      routeCasingRef.current = null;
    }
    if (routeLineRef.current) {
      map.removeLayer(routeLineRef.current);
      routeLineRef.current = null;
    }
    if (courierMarkerRef.current) {
      map.removeLayer(courierMarkerRef.current);
      courierMarkerRef.current = null;
    }
  }, []);

  const calculateRouteBetween = useCallback(
    (s: RoutePoint, e: RoutePoint, bundleOverride?: NavEngineBundle | null) => {
      const activeBundle = bundleOverride || engineRef.current;
      if (!activeBundle) return false;
      stopSimulation(false);
      clearRouteLayers();

      const computed = computeAStarRoute(activeBundle.roads, s.lat, s.lng, e.lat, e.lng);
      if (!computed || computed.coords.length < 2) {
        setRoute(null);
        setRouteStage('No connected road path found');
        return false;
      }

      setRoute(computed);
      setActiveStepIdx(0);
      setTravelledMeters(0);
      setRouteStage('Route ready');

      const map = mapRef.current;
      if (map) {
        routeCasingRef.current = L.polyline(computed.coords, {
          color: '#0a2e7a',
          weight: 8,
          opacity: 0.45,
          lineJoin: 'round',
          lineCap: 'round',
        }).addTo(map);
        routeLineRef.current = L.polyline(computed.coords, {
          color: '#155eef',
          weight: 5,
          opacity: 0.96,
          lineJoin: 'round',
          lineCap: 'round',
        }).addTo(map);
        courierMarkerRef.current = L.circleMarker(computed.coords[0], {
          pane: 'rnavMarkers',
          radius: 7,
          color: '#0f172a',
          weight: 2.5,
          fillColor: '#155eef',
          fillOpacity: 1,
        })
          .addTo(map)
          .bindTooltip('Active courier', { direction: 'top', offset: [0, -8] });
        map.fitBounds(routeLineRef.current.getBounds().pad(0.18));
      }

      emitPosition({ lat: computed.coords[0][0], lng: computed.coords[0][1], source: 'simulated' });
      return true;
    },
    [stopSimulation, clearRouteLayers, emitPosition]
  );

  // Sync facility origin when active facility changes
  useEffect(() => {
    const nextStart: RoutePoint = {
      lat: hub.lat,
      lng: hub.lng,
      label: facility?.name ? `${facility.name} (Origin)` : hub.label,
    };
    setStartPt(nextStart);
    setEndPt(null);
    setRoute(null);
    setTravelledMeters(0);
    setRouteStage('Ready');
    stopSimulation(false);
    clearRouteLayers();
    if (mapRef.current) {
      mapRef.current.setView([hub.lat, hub.lng], 12);
    }
  }, [facility?.id, facility?.name, hub.lat, hub.lng, hub.label, stopSimulation, clearRouteLayers]);

  // Initialize Leaflet map once
  useEffect(() => {
    if (!mapElRef.current || mapRef.current) return;
    const map = L.map(mapElRef.current, { zoomControl: true }).setView([hub.lat, hub.lng], 12);
    const pane = map.createPane('rnavMarkers');
    pane.style.zIndex = '650';

    L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', {
      maxZoom: 18,
      attribution: '&copy; OpenStreetMap contributors',
    }).addTo(map);

    map.on('click', (ev: L.LeafletMouseEvent) => {
      const mode = pickModeRef.current;
      if (!mode) return;
      const lat = Number(ev.latlng.lat.toFixed(5));
      const lng = Number(ev.latlng.lng.toFixed(5));
      const resolvedLabel =
        (engineRef.current && nearestPlaceName(engineRef.current.placeIndex, lat, lng)) ||
        (mode === 'start' ? 'Selected start' : 'Selected destination');

      const pt: RoutePoint = { lat, lng, label: resolvedLabel };
      if (mode === 'start') {
        setStartPt(pt);
        if (pickBothRef.current) {
          setPickMode('end', true);
        } else {
          setPickMode(null, false);
        }
      } else {
        setEndPt(pt);
        const autoCalc = pickBothRef.current;
        setPickMode(null, false);
        if (autoCalc) {
          setStartPt((curStart) => {
            calculateRouteBetween(curStart, pt);
            return curStart;
          });
        }
      }
    });

    mapRef.current = map;

    return () => {
      stopSimulation(false);
      map.remove();
      mapRef.current = null;
      startMarkerRef.current = null;
      endMarkerRef.current = null;
      gpsMarkerRef.current = null;
      routeCasingRef.current = null;
      routeLineRef.current = null;
      courierMarkerRef.current = null;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // Load memoized binary road graph + places index
  useEffect(() => {
    let active = true;
    loadMapNavData()
      .then((bundle) => {
        if (!active) return;
        engineRef.current = bundle;
        setEngineBundle(bundle);
        setLoadError(null);
      })
      .catch((err) => {
        if (!active) return;
        setLoadError(err instanceof Error ? err.message : 'Unable to load offline road network.');
      });
    return () => {
      active = false;
    };
  }, []);

  // Sync start/end Leaflet markers
  useEffect(() => {
    const map = mapRef.current;
    if (!map) return;
    if (startMarkerRef.current) map.removeLayer(startMarkerRef.current);
    startMarkerRef.current = L.marker([startPt.lat, startPt.lng], {
      pane: 'rnavMarkers',
      icon: L.divIcon({ className: 'rnav-pin rnav-pin--start', iconSize: [18, 18], iconAnchor: [9, 9] }),
      zIndexOffset: 1000,
    })
      .addTo(map)
      .bindTooltip(`Start: ${startPt.label}`, { direction: 'top', offset: [0, -10] });
  }, [startPt]);

  useEffect(() => {
    const map = mapRef.current;
    if (!map) return;
    if (endMarkerRef.current) {
      map.removeLayer(endMarkerRef.current);
      endMarkerRef.current = null;
    }
    if (endPt) {
      endMarkerRef.current = L.marker([endPt.lat, endPt.lng], {
        pane: 'rnavMarkers',
        icon: L.divIcon({ className: 'rnav-pin rnav-pin--end', iconSize: [18, 18], iconAnchor: [9, 9] }),
        zIndexOffset: 1000,
      })
        .addTo(map)
        .bindTooltip(`Destination: ${endPt.label}`, { direction: 'top', offset: [0, -10] });
    }
  }, [endPt]);

  // Escape closes Route Planner drawer
  useEffect(() => {
    const onKeyDown = (ev: KeyboardEvent) => {
      if (ev.key === 'Escape' && drawerOpen) setDrawerOpen(false);
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [drawerOpen]);

  // Debounced place searches
  useEffect(() => {
    if (!engineBundle || startQuery.trim().length < 2) {
      setStartResults([]);
      setStartActiveIdx(-1);
      return;
    }
    const id = window.setTimeout(() => {
      const hits = searchPlaces(engineBundle.placeIndex, startQuery, 8);
      setStartResults(hits);
      setStartActiveIdx(hits.length ? 0 : -1);
    }, 120);
    return () => window.clearTimeout(id);
  }, [startQuery, engineBundle]);

  useEffect(() => {
    if (!engineBundle || endQuery.trim().length < 2) {
      setEndResults([]);
      setEndActiveIdx(-1);
      return;
    }
    const id = window.setTimeout(() => {
      const hits = searchPlaces(engineBundle.placeIndex, endQuery, 8);
      setEndResults(hits);
      setEndActiveIdx(hits.length ? 0 : -1);
    }, 120);
    return () => window.clearTimeout(id);
  }, [endQuery, engineBundle]);

  // Live GPS tracking via navigator.geolocation
  useEffect(() => {
    const map = mapRef.current;
    if (!useGps) {
      if (gpsWatchRef.current !== null && navigator.geolocation?.clearWatch) {
        navigator.geolocation.clearWatch(gpsWatchRef.current);
        gpsWatchRef.current = null;
      }
      if (gpsMarkerRef.current && map) {
        map.removeLayer(gpsMarkerRef.current);
        gpsMarkerRef.current = null;
      }
      setGpsError(null);
      return;
    }

    if (!navigator.geolocation?.watchPosition) {
      setGpsError('Geolocation is not supported in this browser.');
      setUseGps(false);
      return;
    }

    setGpsError(null);
    gpsWatchRef.current = navigator.geolocation.watchPosition(
      (pos) => {
        const { latitude, longitude } = pos.coords;
        const m = mapRef.current;
        if (m) {
          if (!gpsMarkerRef.current) {
            gpsMarkerRef.current = L.marker([latitude, longitude], {
              pane: 'rnavMarkers',
              icon: L.divIcon({ className: 'rnav-gps-dot', iconSize: [14, 14], iconAnchor: [7, 7] }),
              zIndexOffset: 1100,
            })
              .addTo(m)
              .bindTooltip('Live GPS', { direction: 'top', offset: [0, -10] });
          } else {
            gpsMarkerRef.current.setLatLng([latitude, longitude]);
          }
          if (followCameraRef.current && !navStateRef.current) {
            m.panTo([latitude, longitude], { animate: true, duration: 0.35 });
          }
        }
        emitPosition({ lat: latitude, lng: longitude, source: 'gps' });
      },
      (err) => {
        setGpsError(err.message || 'Unable to acquire live GPS location.');
        setUseGps(false);
      },
      { enableHighAccuracy: true, maximumAge: 5000, timeout: 10000 }
    );

    return () => {
      if (gpsWatchRef.current !== null && navigator.geolocation?.clearWatch) {
        navigator.geolocation.clearWatch(gpsWatchRef.current);
        gpsWatchRef.current = null;
      }
    };
  }, [useGps, emitPosition]);

  const startSimulation = useCallback(() => {
    if (!route || !routeSegments.length) return;
    stopSimulation(false);
    const total = route.distance;
    const initial = travelledMeters > 0 && travelledMeters < total ? travelledMeters : 0;
    navStateRef.current = {
      distance: initial,
      speedMps: (Math.max(5, Math.min(100, speedKmh)) * 1000) / 3600,
      lastTs: performance.now(),
    };
    setIsSimulating(true);
    setRouteStage('Navigating');

    const tick = (now: number) => {
      const st = navStateRef.current;
      if (!st) return;
      const dt = Math.max(0, (now - st.lastTs) / 1000);
      st.lastTs = now;
      st.distance = Math.min(total, st.distance + st.speedMps * dt);
      setTravelledMeters(st.distance);

      const seg = routeSegments.find((s) => st.distance <= s.end) || routeSegments[routeSegments.length - 1];
      const t = seg.dist > 0 ? (st.distance - seg.start) / seg.dist : 0;
      const lat = seg.a[0] + (seg.b[0] - seg.a[0]) * t;
      const lng = seg.a[1] + (seg.b[1] - seg.a[1]) * t;

      courierMarkerRef.current?.setLatLng([lat, lng]);
      if (followCameraRef.current) {
        mapRef.current?.panTo([lat, lng], { animate: false });
      }
      emitPosition({ lat, lng, source: 'simulated' }, true);

      // Update active maneuver step
      for (let i = route.steps.length - 1; i >= 0; i--) {
        const rs = route.steps[i];
        if (rs.type === 'arrive') continue;
        if (seg.index >= rs.startIndex && seg.index <= rs.endIndex) {
          setActiveStepIdx(i);
          break;
        }
      }

      if (st.distance >= total) {
        setActiveStepIdx(route.steps.length - 1);
        navStateRef.current = null;
        navFrameRef.current = null;
        setIsSimulating(false);
        setRouteStage('Arrived');
        const endCoord = route.coords[route.coords.length - 1];
        emitPosition({ lat: endCoord[0], lng: endCoord[1], source: 'simulated' });
        return;
      }

      navFrameRef.current = requestAnimationFrame(tick);
    };

    navFrameRef.current = requestAnimationFrame(tick);
  }, [route, routeSegments, speedKmh, travelledMeters, stopSimulation, emitPosition]);

  const handleSelectPlace = (type: 'start' | 'end', place: PlaceRecord) => {
    const pt: RoutePoint = { lat: place.lat, lng: place.lng, label: place.name };
    mapRef.current?.flyTo([place.lat, place.lng], Math.max(mapRef.current?.getZoom() || 13, 14), {
      animate: true,
      duration: 0.35,
    });
    if (type === 'start') {
      setStartPt(pt);
      setStartQuery(place.name);
      setStartResults([]);
      if (endPt) calculateRouteBetween(pt, endPt);
    } else {
      setEndPt(pt);
      setEndQuery(place.name);
      setEndResults([]);
      calculateRouteBetween(startPt, pt);
    }
  };

  const handleRecenter = () => {
    const pt =
      courierMarkerRef.current?.getLatLng() ||
      gpsMarkerRef.current?.getLatLng() ||
      startMarkerRef.current?.getLatLng();
    if (pt) mapRef.current?.panTo([pt.lat, pt.lng], { animate: true, duration: 0.35 });
  };

  const handleFitRoute = () => {
    if (routeLineRef.current) {
      mapRef.current?.fitBounds(routeLineRef.current.getBounds().pad(0.18));
    } else if (startMarkerRef.current && endMarkerRef.current) {
      mapRef.current?.fitBounds(
        L.latLngBounds(startMarkerRef.current.getLatLng(), endMarkerRef.current.getLatLng()).pad(0.2)
      );
    }
  };

  const activeStep = route?.steps[activeStepIdx] || null;
  const progressPct = route && route.distance > 0 ? Math.min(100, (travelledMeters / route.distance) * 100) : 0;

  return (
    <section className="driver-nav-container" data-testid="driver-navigation-panel" aria-label="Route navigation workspace">
      <div className="driver-nav-toolbar">
        <div className="driver-nav-toolbar-group">
          <label className="driver-nav-label" htmlFor="nav-shipment-select">
            Shipment
          </label>
          <select
            id="nav-shipment-select"
            className="driver-nav-select"
            value={shipment?.shipmentId || ''}
            onChange={(e) => {
              const id = e.target.value;
              onSelectShipment(id ? availableShipments.find((s) => s.shipmentId === id) || null : null);
            }}
            data-testid="nav-shipment-select"
          >
            <option value="">Free route planning ({facility?.name || 'Nepal Hub'})</option>
            {availableShipments.map((s) => (
              <option key={s.shipmentId} value={s.shipmentId}>
                {s.shipmentNumber} — {s.packages.length} pkg ({s.carrierCode})
              </option>
            ))}
          </select>

          <Button
            variant={useGps ? 'primary' : 'secondary'}
            size="sm"
            leftIcon={<Navigation size={14} aria-hidden="true" />}
            onClick={() => setUseGps((v) => !v)}
            aria-pressed={useGps}
            data-testid="nav-gps-toggle-btn"
          >
            {useGps ? 'Live GPS On' : 'Use Live GPS'}
          </Button>

          {canExecuteDelivery && pendingPodPackage && onQuickPod && (
            <Button
              variant="secondary"
              size="sm"
              onClick={() =>
                onQuickPod({
                  packageId: pendingPodPackage.packageId,
                  packageNumber: pendingPodPackage.packageNumber,
                })
              }
              data-testid="nav-quick-pod-btn"
            >
              Capture POD ({pendingPodPackage.packageNumber})
            </Button>
          )}
        </div>

        <div className="driver-nav-toolbar-group">
          <span className="driver-nav-telemetry" data-testid="nav-telemetry-pill">
            <span
              className={`driver-nav-status-dot${useGps ? ' is-gps' : engineBundle ? ' is-ready' : ''}`}
              aria-hidden="true"
            />
            {lastPos
              ? `${lastPos.lat.toFixed(5)}, ${lastPos.lng.toFixed(5)} (${lastPos.source.toUpperCase()})`
              : engineBundle
                ? 'Engine Ready'
                : 'Loading Map…'}
          </span>
        </div>
      </div>

      {!isNepal && (
        <div data-testid="nav-region-notice">
          <Alert tone="info">
            Active facility ({facility?.name || 'current hub'}) is outside Nepal. Offline road-graph routing currently covers Nepal major highways and Kathmandu Valley corridors.
          </Alert>
        </div>
      )}

      {gpsError && (
        <div data-testid="nav-gps-error">
          <Alert tone="danger">{gpsError}</Alert>
        </div>
      )}

      {loadError && (
        <Alert tone="danger" title="Offline road data unavailable">
          {loadError}
        </Alert>
      )}

      <div className="rnav-shell" data-testid="native-route-map">
        <div
          ref={mapElRef}
          className={`rnav-map-canvas${pickMode ? ' is-picking' : ''}`}
          role="application"
          aria-label="Interactive Nepal route map"
        />

        {!engineBundle && !loadError && (
          <div className="rnav-loading-pill" role="status" aria-live="polite">
            <Spinner label="Loading road network" />
            <span>Loading road network…</span>
          </div>
        )}

        {/* Top Turn-by-Turn Guidance Banner */}
        <section className="rnav-banner" role="status" aria-live="polite">
          <div className="rnav-banner-icon" aria-hidden="true">
            <StepIcon type={activeStep?.type || 'continue'} size={20} />
          </div>
          <div className="rnav-banner-body">
            <div className="rnav-banner-top">
              <span className="rnav-banner-dist">
                {activeStep
                  ? activeStep.type === 'arrive'
                    ? 'Arriving'
                    : formatTurnDistance(activeStep.distance)
                  : '—'}
              </span>
              <span className="rnav-banner-stage">{routeStage}</span>
            </div>
            <h2 className="rnav-banner-street">
              {activeStep ? activeStep.label : 'Select start & destination'}
            </h2>
            <p className="rnav-banner-sub">
              {endPt
                ? `Destination: ${endPt.label}`
                : 'Open route planner to search places or pick on map.'}
            </p>
          </div>
          <button
            type="button"
            className={`rnav-banner-toggle${drawerOpen ? ' is-open' : ''}`}
            onClick={() => setDrawerOpen((v) => !v)}
            aria-expanded={drawerOpen}
            aria-label={drawerOpen ? 'Close route planner' : 'Open route planner'}
            title={drawerOpen ? 'Close route planner' : 'Open route planner'}
            data-testid="rnav-drawer-toggle"
          >
            {drawerOpen ? <X size={18} aria-hidden="true" /> : <SlidersHorizontal size={18} aria-hidden="true" />}
          </button>
        </section>

        {/* Right Floating Controls */}
        <div className="rnav-controls" aria-label="Map controls">
          <button
            type="button"
            className="rnav-ctrl-btn"
            onClick={handleRecenter}
            aria-label="Recenter on active point"
            title="Recenter on active point"
          >
            <Crosshair size={18} aria-hidden="true" />
          </button>
          <button
            type="button"
            className={`rnav-ctrl-btn${followCamera ? ' is-active' : ''}`}
            onClick={() => setFollowCamera((v) => !v)}
            aria-label="Toggle camera follow"
            aria-pressed={followCamera}
            title="Toggle camera follow"
          >
            <LocateFixed size={18} aria-hidden="true" />
          </button>
          <button
            type="button"
            className="rnav-ctrl-btn"
            onClick={handleFitRoute}
            aria-label="Fit full route"
            title="Fit full route"
          >
            <Maximize2 size={18} aria-hidden="true" />
          </button>
        </div>

        {/* Speed indicator */}
        <div className="rnav-speed-badge" aria-label="Configured route speed">
          <span className="rnav-speed-val">{speedKmh}</span>
          <span className="rnav-speed-unit">km/h</span>
        </div>

        {/* Bottom ETA & Primary Action Sheet */}
        <section className="rnav-sheet" aria-label="Trip summary and navigation controls">
          <div className="rnav-sheet-info">
            <div className="rnav-sheet-metrics">
              <span className="rnav-sheet-eta" data-testid="rnav-eta">
                {route ? formatEtaMinutes(route.distance, speedKmh) : '—'}
              </span>
              <span className="rnav-sheet-sep" aria-hidden="true">&middot;</span>
              <span className="rnav-sheet-dist" data-testid="rnav-dist">
                {route ? formatDistanceKm(route.distance) : '—'}
              </span>
            </div>
            <p className="rnav-sheet-dest">
              {endPt ? `To ${endPt.label}` : 'No active destination'}
            </p>
          </div>
          <div className="rnav-sheet-actions">
            <Button
              variant="primary"
              size="sm"
              disabled={!route || isSimulating}
              leftIcon={<Play size={13} aria-hidden="true" />}
              onClick={startSimulation}
              data-testid="rnav-start-btn"
            >
              {isSimulating ? 'Running' : travelledMeters > 0 && route && travelledMeters < route.distance ? 'Resume' : 'Start'}
            </Button>
            <Button
              variant="secondary"
              size="sm"
              disabled={!isSimulating}
              leftIcon={<Pause size={13} aria-hidden="true" />}
              onClick={() => stopSimulation(true)}
            >
              Pause
            </Button>
          </div>
          <div className="rnav-progress" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(progressPct)}>
            <div className="rnav-progress-bar" style={{ width: `${progressPct.toFixed(1)}%` }} />
          </div>
        </section>

        {/* Collapsible Route Planner Drawer */}
        {drawerOpen && (
          <aside className="rnav-drawer" aria-label="Route planner and turn-by-turn steps" data-testid="rnav-drawer">
            <div className="rnav-drawer-header">
              <h3 className="rnav-drawer-title">Route planner</h3>
              <IconButton
                size="sm"
                variant="ghost"
                aria-label="Close route planner"
                icon={<X size={16} aria-hidden="true" />}
                onClick={() => setDrawerOpen(false)}
              />
            </div>

            <div className="rnav-tabs" role="tablist" aria-label="Planner sections">
              <button
                type="button"
                role="tab"
                aria-selected={drawerTab === 'setup'}
                className={`rnav-tab${drawerTab === 'setup' ? ' is-active' : ''}`}
                onClick={() => setDrawerTab('setup')}
                data-testid="rnav-tab-setup"
              >
                Setup
              </button>
              <button
                type="button"
                role="tab"
                aria-selected={drawerTab === 'steps'}
                className={`rnav-tab${drawerTab === 'steps' ? ' is-active' : ''}`}
                onClick={() => setDrawerTab('steps')}
                data-testid="rnav-tab-steps"
              >
                Turn steps <Badge tone={drawerTab === 'steps' ? 'info' : 'neutral'}>{route?.steps.length ?? 0}</Badge>
              </button>
            </div>

            <div className="rnav-drawer-body">
              {drawerTab === 'setup' ? (
                <>
                  <div className="rnav-field">
                    <label htmlFor="rnav-start-search">Start location</label>
                    <div className="rnav-search-row">
                      <input
                        id="rnav-start-search"
                        className="rnav-input"
                        type="text"
                        value={startQuery}
                        onChange={(e) => setStartQuery(e.target.value)}
                        onKeyDown={(e) => {
                          if (e.key === 'Escape') setStartResults([]);
                          else if (e.key === 'ArrowDown' && startResults.length) {
                            e.preventDefault();
                            setStartActiveIdx((i) => (i + 1) % startResults.length);
                          } else if (e.key === 'ArrowUp' && startResults.length) {
                            e.preventDefault();
                            setStartActiveIdx((i) => (i - 1 + startResults.length) % startResults.length);
                          } else if (e.key === 'Enter' && startResults.length) {
                            e.preventDefault();
                            handleSelectPlace('start', startResults[Math.max(0, startActiveIdx)]);
                          }
                        }}
                        placeholder="Search place (e.g. Kathmandu, Ratna Park)"
                        autoComplete="off"
                      />
                      <Button
                        size="sm"
                        variant="secondary"
                        disabled={!startResults.length}
                        onClick={() => handleSelectPlace('start', startResults[Math.max(0, startActiveIdx)])}
                      >
                        Set
                      </Button>
                    </div>
                    {startResults.length > 0 && (
                      <div className="rnav-search-results" role="listbox">
                        {startResults.map((p, idx) => (
                          <button
                            key={`${p.name}-${p.lat}-${p.lng}`}
                            type="button"
                            role="option"
                            aria-selected={idx === startActiveIdx}
                            className={`rnav-search-item${idx === startActiveIdx ? ' is-active' : ''}`}
                            onClick={() => handleSelectPlace('start', p)}
                          >
                            <strong>{p.name}</strong>
                            <span>
                              {p.alias ? `${p.alias} · ` : ''}
                              {p.lat.toFixed(4)}, {p.lng.toFixed(4)}
                            </span>
                          </button>
                        ))}
                      </div>
                    )}
                    <div className="rnav-point-summary">
                      <span className="rnav-dot rnav-dot--start" aria-hidden="true" />
                      <span className="rnav-point-name">{startPt.label}</span>
                      <span className="rnav-point-coords">
                        {startPt.lat.toFixed(5)}, {startPt.lng.toFixed(5)}
                      </span>
                    </div>
                  </div>

                  <div className="rnav-field">
                    <label htmlFor="rnav-end-search">Destination</label>
                    <div className="rnav-search-row">
                      <input
                        id="rnav-end-search"
                        className="rnav-input"
                        type="text"
                        value={endQuery}
                        onChange={(e) => setEndQuery(e.target.value)}
                        onKeyDown={(e) => {
                          if (e.key === 'Escape') setEndResults([]);
                          else if (e.key === 'ArrowDown' && endResults.length) {
                            e.preventDefault();
                            setEndActiveIdx((i) => (i + 1) % endResults.length);
                          } else if (e.key === 'ArrowUp' && endResults.length) {
                            e.preventDefault();
                            setEndActiveIdx((i) => (i - 1 + endResults.length) % endResults.length);
                          } else if (e.key === 'Enter' && endResults.length) {
                            e.preventDefault();
                            handleSelectPlace('end', endResults[Math.max(0, endActiveIdx)]);
                          }
                        }}
                        placeholder="Search destination (e.g. पोखरा, TIA Airport)"
                        autoComplete="off"
                        data-testid="rnav-end-search"
                      />
                      <Button
                        size="sm"
                        variant="secondary"
                        disabled={!endResults.length}
                        onClick={() => handleSelectPlace('end', endResults[Math.max(0, endActiveIdx)])}
                      >
                        Set
                      </Button>
                    </div>
                    {endResults.length > 0 && (
                      <div className="rnav-search-results" role="listbox" data-testid="rnav-end-results">
                        {endResults.map((p, idx) => (
                          <button
                            key={`${p.name}-${p.lat}-${p.lng}`}
                            type="button"
                            role="option"
                            aria-selected={idx === endActiveIdx}
                            className={`rnav-search-item${idx === endActiveIdx ? ' is-active' : ''}`}
                            onClick={() => handleSelectPlace('end', p)}
                          >
                            <strong>{p.name}</strong>
                            <span>
                              {p.alias ? `${p.alias} · ` : ''}
                              {p.lat.toFixed(4)}, {p.lng.toFixed(4)}
                            </span>
                          </button>
                        ))}
                      </div>
                    )}
                    <div className="rnav-point-summary">
                      <span className="rnav-dot rnav-dot--end" aria-hidden="true" />
                      <span className="rnav-point-name">{endPt?.label || 'Not selected'}</span>
                      {endPt && (
                        <span className="rnav-point-coords">
                          {endPt.lat.toFixed(5)}, {endPt.lng.toFixed(5)}
                        </span>
                      )}
                    </div>
                  </div>

                  <div className="rnav-pick-row">
                    <Button size="sm" variant={pickMode === 'start' ? 'primary' : 'secondary'} onClick={() => setPickMode('start', false)}>
                      Pick start
                    </Button>
                    <Button size="sm" variant={pickMode === 'end' ? 'primary' : 'secondary'} onClick={() => setPickMode('end', false)}>
                      Pick end
                    </Button>
                    <Button size="sm" variant="secondary" onClick={() => setPickMode('start', true)}>
                      Pick both
                    </Button>
                  </div>

                  {pickMode && (
                    <Alert tone="info">
                      Click on the map to place {pickMode === 'start' ? 'Start' : 'Destination'}.
                    </Alert>
                  )}

                  <div className="rnav-grid-2">
                    <div className="rnav-field">
                      <label htmlFor="rnav-speed">Speed (km/h)</label>
                      <input
                        id="rnav-speed"
                        className="rnav-input"
                        type="number"
                        min={5}
                        max={100}
                        value={speedKmh}
                        onChange={(e) => setSpeedKmh(Math.max(5, Math.min(100, Number(e.target.value) || 30)))}
                      />
                    </div>
                    <div className="rnav-field">
                      <label htmlFor="rnav-follow">Camera follow</label>
                      <label className="rnav-switch-row" htmlFor="rnav-follow">
                        <input
                          id="rnav-follow"
                          type="checkbox"
                          checked={followCamera}
                          onChange={(e) => setFollowCamera(e.target.checked)}
                        />
                        <span>Keep centered</span>
                      </label>
                    </div>
                  </div>

                  <div className="rnav-action-row">
                    <Button
                      variant="primary"
                      disabled={!engineBundle || !endPt}
                      onClick={() => {
                        if (endPt && calculateRouteBetween(startPt, endPt)) {
                          setDrawerTab('steps');
                        }
                      }}
                    >
                      Calculate route
                    </Button>
                    <Button
                      variant="ghost"
                      onClick={() => {
                        stopSimulation(false);
                        clearRouteLayers();
                        setRoute(null);
                        setEndPt(null);
                        setTravelledMeters(0);
                        setRouteStage('Ready');
                      }}
                    >
                      Clear
                    </Button>
                  </div>

                  <div className="rnav-inline-stats">
                    <div>
                      <span className="rnav-stat-label">Distance</span>
                      <strong>{route ? formatDistanceKm(route.distance) : '—'}</strong>
                    </div>
                    <div>
                      <span className="rnav-stat-label">ETA</span>
                      <strong>{route ? formatEtaMinutes(route.distance, speedKmh) : '—'}</strong>
                    </div>
                  </div>
                </>
              ) : (
                <div className="rnav-steps-list" data-testid="rnav-steps-list">
                  {!route || route.steps.length === 0 ? (
                    <p style={{ fontSize: 12.5, color: 'var(--ds-text-secondary)', textAlign: 'center', margin: '16px 0' }}>
                      Calculate a route to view turn-by-turn directions.
                    </p>
                  ) : (
                    route.steps.map((step, idx) => (
                      <button
                        key={`${idx}-${step.startIndex}`}
                        type="button"
                        className={`rnav-step-btn${idx === activeStepIdx ? ' is-active' : ''}`}
                        onClick={() => {
                          setActiveStepIdx(idx);
                          const coord = route.coords[step.startIndex];
                          if (coord) mapRef.current?.panTo(coord, { animate: true, duration: 0.3 });
                        }}
                      >
                        <div className="rnav-step-icon">
                          <StepIcon type={step.type} size={15} />
                        </div>
                        <div className="rnav-step-content">
                          <strong>{step.label}</strong>
                          <span>
                            {step.type === 'arrive'
                              ? 'Final stop'
                              : step.distance > 0
                                ? `${formatTurnDistance(step.distance)} · ${formatEtaMinutes(step.distance, speedKmh)}`
                                : 'Maneuver'}
                          </span>
                        </div>
                      </button>
                    ))
                  )}
                </div>
              )}
            </div>
          </aside>
        )}
      </div>

      <div className="driver-nav-footer-strip">
        <span>
          Open the Route Planner icon in the top-right corner of the map to search Nepali or English places, pick stops on the map, and simulate turn-by-turn routes.
        </span>
        {engineBundle && (
          <div className="driver-nav-stats" data-testid="nav-engine-stats">
            <span>Loaded in {engineBundle.stats.loadMs} ms</span>
            <span>{engineBundle.stats.nodes.toLocaleString()} junctions</span>
            <span>{engineBundle.stats.edges.toLocaleString()} road edges</span>
            <span>{engineBundle.stats.places.toLocaleString()} places</span>
          </div>
        )}
      </div>
    </section>
  );
};

export default RouteNavigationMap;
