import type OlMap from 'ol/Map';
import Feature from 'ol/Feature';
import GeometryCollection from 'ol/geom/GeometryCollection';
import type {Geometry} from 'ol/geom';
import LineString from 'ol/geom/LineString';
import Point from 'ol/geom/Point';
import Polygon from 'ol/geom/Polygon';
import {describe, expect, it} from 'vitest';

import {paintHighlights} from './highlightCanvas';

const RING = [[0, 0], [10, 0], [10, 10], [0, 0]];
const LINE = [[20, 0], [30, 0], [30, 10]];

/** Vẽ một hình rồi trả thứ tự lệnh của canvas, chỉ giữ bắt đầu đường, nét và nền. */
function draw(geometry: Geometry, closed: boolean): string[] {
  const calls: string[] = [];
  const context = new Proxy({} as Record<string, unknown>, {
    get: (target, name: string) =>
      target[name] ??
      (() => {
        if (['beginPath', 'stroke', 'fill'].includes(name)) calls.push(name);
      }),
  });
  const canvas = {style: {}, getContext: () => context} as unknown as HTMLCanvasElement;
  const map = {
    isRendered: () => true,
    getSize: () => [100, 100],
    getPixelFromCoordinate: (coordinate: number[]) => coordinate,
  } as unknown as OlMap;
  paintHighlights(canvas, map, [{feature: new Feature(geometry), stroke: '#ff0000', width: 3, closed}]);
  return calls;
}

describe('tô sáng khối chèn', () => {
  it('mỗi phần một đường riêng; chỉ phần kín và điểm có nền, dù cả khối là closed', () => {
    const block = new GeometryCollection([new Polygon([RING]), new LineString(LINE), new Point([40, 40])]);
    expect(draw(block, true)).toEqual(['beginPath', 'stroke', 'fill', 'beginPath', 'stroke', 'beginPath', 'stroke', 'fill']);
  });

  it('đường đứng riêng vẫn theo closed như trước', () => {
    expect(draw(new LineString(RING), true)).toEqual(['beginPath', 'stroke', 'fill']);
    expect(draw(new LineString(LINE), false)).toEqual(['beginPath', 'stroke']);
  });
});
