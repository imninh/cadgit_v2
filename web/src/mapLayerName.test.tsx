import {act, screen} from '@testing-library/react';
import type OlMap from 'ol/Map';
import {describe, expect, it, vi} from 'vitest';

vi.mock('@primer/live-region-element', () => ({
  announce: vi.fn(() => ({cancel: () => {}})),
  announceFromElement: vi.fn(() => ({cancel: () => {}})),
  getLiveRegionContainer: vi.fn(() => document.body),
}));

vi.mock('./lib/highlightCanvas', () => ({paintHighlights: vi.fn()}));

import type {DisplayFeature, LayerSummary} from './api/client';
import {MapView} from './components/MapView';
import {renderWithProviders} from './testing';

/** Chú thích nổi ghi tên layer, không ghi khóa. Fixture tự dựng. */

const LAYERS = [
  {key: 'THOáT NướC', name: 'Thoát nước', props: {color: 'aci:1'}, objectCount: 1},
] as unknown as LayerSummary[];

async function hover() {
  const mapRef: React.MutableRefObject<OlMap | null> = {current: null};
  const features = [
    {
      type: 'Feature',
      geometry: {type: 'LineString', coordinates: [[0, 0], [10, 0]]},
      properties: {oid: '0a1b2c3d-0000-4000-8000-000000000001', layer: 'THOáT NướC', type: 'Line', color: 'bylayer'},
    },
  ] as unknown as DisplayFeature[];
  renderWithProviders(
    <MapView
      layers={LAYERS}
      features={features}
      visible={new Set(['THOáT NướC'])}
      selectedOid={null}
      hoveredOid={null}
      dark={false}
      onSelect={() => {}}
      onHover={() => {}}
      mapRef={mapRef}
    />,
  );
  await act(async () => {
    const originalEvent = {clientX: 10, clientY: 10};
    mapRef.current?.dispatchEvent({type: 'pointermove', coordinate: [5, 0], originalEvent} as never);
    await new Promise<void>(resolve => setTimeout(resolve, 30));
  });
  return screen.getByRole('tooltip');
}

describe('tên layer trong chú thích của MapView', () => {
  it('hiện tên, không hiện khóa', async () => {
    const tooltip = await hover();
    expect(tooltip).toHaveTextContent('Line · Thoát nước');
    expect(tooltip).not.toHaveTextContent('THOáT NướC');
  });

});
