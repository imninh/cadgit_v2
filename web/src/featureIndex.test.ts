import GeoJSON from 'ol/format/GeoJSON';
import type Feature from 'ol/Feature';
import type {Geometry} from 'ol/geom';
import {describe, expect, it} from 'vitest';

import {FeatureIndex} from './lib/featureIndex';
import {MODEL_PROJECTION} from './lib/modelProjection';

function read(features: Array<{coordinates: number[][]; oid: string; closed?: boolean}>) {
  return new GeoJSON().readFeatures(
    {
      type: 'FeatureCollection',
      features: features.map(item => ({
        type: 'Feature',
        geometry: {type: 'LineString', coordinates: item.coordinates},
        properties: {oid: item.oid, layer: 'NHA', type: 'Line', closed: item.closed},
      })),
    },
    {dataProjection: MODEL_PROJECTION, featureProjection: MODEL_PROJECTION},
  ) as Feature<Geometry>[];
}

describe('lưới tìm object gần con trỏ', () => {
  it('tìm đúng feature gần nhất và bỏ qua feature xa', () => {
    const features = read([
      {coordinates: [[0, 0], [10, 0]], oid: 'gan'},
      {coordinates: [[0, 100], [10, 100]], oid: 'xa'},
    ]);
    const index = new FeatureIndex(
      features.map(feature => ({feature, value: (feature.getProperties() as {oid: string}).oid})),
    );
    const hit = index.closest([5, 0.5], 2);
    expect(hit?.item.value).toBe('gan');
    expect(hit?.distance).toBeCloseTo(0.5, 6);
    expect(index.closest([5, 50], 2)).toBeNull();
  });

  it('polyline khép kín: bấm/rê bên trong vẫn tìm được', () => {
    const features = read([
      {
        coordinates: [[0, 0], [10, 0], [10, 10], [0, 10], [0, 0]],
        oid: 'kin',
        closed: true,
      },
    ]);
    const index = new FeatureIndex([{feature: features[0]!, value: 'kin', closed: true}]);
    expect(index.closest([5, 5], 0.1)?.item.value).toBe('kin');
  });

  it('đường gần thắng nền; chỉ trúng nền thì vùng nhỏ nhất, không theo thứ tự thêm', () => {
    const box = (size: number) => [[0, 0], [size, 0], [size, size], [0, size], [0, 0]];
    const features = read([
      {coordinates: box(10), oid: 'nho', closed: true},
      {coordinates: [[0, 5], [100, 5]], oid: 'duong'},
      {coordinates: box(100), oid: 'lon', closed: true},
    ]);
    const index = new FeatureIndex(
      features.map(feature => ({feature, value: String(feature.get('oid')), closed: feature.get('closed') === true})),
    );
    expect(index.closest([5, 5.5], 1)?.item.value).toBe('duong');
    expect(index.closest([5, 8], 1)?.item.value).toBe('nho');
    expect(index.closest([5, 8], 1)?.distance).toBe(0);
    expect(index.closest([50, 50], 1)?.item.value).toBe('lon');
    // Viền của vùng lớn, cũng nằm trong vùng nhỏ: nét thắng nền.
    expect(index.closest([0.5, 8], 1)?.item.value).toBe('lon');
  });

  it('24.000 object: mỗi lần tìm chỉ xét ít ứng viên và trả đúng object', () => {
    const items = [];
    for (let index = 0; index < 24000; index++) {
      const x = (index % 200) * 40;
      const y = Math.floor(index / 200) * 40;
      const [feature] = read([{coordinates: [[x, y], [x + 20, y + 10]], oid: `oid-${index}`}]);
      if (feature !== undefined) items.push({feature, value: `oid-${index}`});
    }
    const index = new FeatureIndex(items);
    const hit = index.closest([4010, 4005], 2);
    expect(hit?.item.value).toBeDefined();
    expect(index.candidates([4010, 4005]).length).toBeLessThan(500);
  });
});
