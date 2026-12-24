import React, { Suspense, lazy } from 'react';
import type { NavPositionUpdate, RouteNavigationMapProps } from './RouteNavigationMap';
import { LoadingState } from '../ui';

const LazyRouteNavigationMap = lazy(() => import('./RouteNavigationMap'));

export type { NavPositionUpdate };
export type DriverNavigationPanelProps = RouteNavigationMapProps;

export const DriverNavigationPanel: React.FC<DriverNavigationPanelProps> = (props) => (
  <Suspense fallback={<LoadingState label="Loading route navigation module…" />}>
    <LazyRouteNavigationMap {...props} />
  </Suspense>
);
