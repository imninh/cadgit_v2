import {describe, expect, it} from 'vitest';

import {countVertices, geometryVertices, splitOidVersions} from './pages/ObjectHistoryPage';

function feature(oid: string) {
  return {type: 'Feature', geometry: {type: 'Point', coordinates: [1, 2]}, properties: {oid}} as never;
}

describe('lich su object', () => {
  it('tach ban cu / ban nay theo loai thay doi', () => {
    const diff = {
      added: {features: [feature('a')]},
      removed: {features: [feature('b')]},
      modifiedOld: {features: [feature('c')]},
      modifiedNew: {features: [feature('c')]},
      moved: {features: [feature('d')]},
    };
    expect(splitOidVersions(diff, 'a', 'add').newFeatures).toHaveLength(1);
    expect(splitOidVersions(diff, 'a', 'add').oldFeatures).toHaveLength(0);
    expect(splitOidVersions(diff, 'b', 'delete').oldFeatures).toHaveLength(1);
    expect(splitOidVersions(diff, 'b', 'delete').newFeatures).toHaveLength(0);
    const mod = splitOidVersions(diff, 'c', 'modify');
    expect(mod.oldFeatures).toHaveLength(1);
    expect(mod.newFeatures).toHaveLength(1);
    expect(splitOidVersions(diff, 'zzz', 'modify').newFeatures).toHaveLength(0);
  });

  it('dem dinh hinh hoc', () => {
    expect(countVertices([1, 2])).toBe(1);
    expect(countVertices([[0, 0], [1, 1], [2, 0]])).toBe(3);
    expect(countVertices([[[0, 0], [1, 1]]])).toBe(2);
    expect(countVertices([])).toBe(0);
    expect(countVertices(null)).toBe(0);
  });

  it('khối chèn: cộng đỉnh của mọi phần', () => {
    const point = {type: 'Point', coordinates: [1, 2]};
    const line = {type: 'LineString', coordinates: [[0, 0], [1, 1]]};
    expect(geometryVertices(line)).toBe(2);
    expect(geometryVertices({type: 'GeometryCollection', geometries: [point, line, line]})).toBe(5);
  });
});
