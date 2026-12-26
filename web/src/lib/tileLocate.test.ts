import {describe, expect, it} from 'vitest';
import {buffer, createEmpty, extend, getIntersection, intersects, isEmpty, type Extent} from 'ol/extent';

import type {ObjectHistoryEntry} from '../api/client';
import {modelTileGrid} from './tileMode';
import {
  isFullOid,
  latestObjectState,
  locateInTiles,
  probeZoom,
  type FetchTile,
  type OlTileCoord,
  type TileContent,
} from './tileLocate';

/** Fixture tự dựng: object chỉ có oid, layer và khung (đơn vị bản vẽ). */
interface FakeObject {
  oid: string;
  layer: string;
  extent: Extent;
}

/**
 * Giả máy chủ tile theo đúng quy tắc của `server/src/read/tiles.ts`: ô cạnh
 * S = 2^(20-z); bỏ hình có cạnh lớn nhất nhỏ hơn S/512; cắt theo ô kèm vùng
 * đệm 64/4096; ô rỗng trả `null` (204).
 */
function fakeServer(objects: readonly FakeObject[]) {
  const grid = modelTileGrid();
  const calls: Array<{coord: OlTileCoord; layer?: string}> = [];
  const fetchTile: FetchTile = async (coord, layer) => {
    calls.push({coord, layer});
    const tile = grid.getTileCoordExtent(coord);
    const span = (tile[2] ?? 0) - (tile[0] ?? 0);
    const clip = buffer(tile, (span * 64) / 4096);
    const content: TileContent = {extent: createEmpty(), objects: new Map()};
    const map = content.objects as Map<string, Extent>;
    for (const object of objects) {
      if (layer !== undefined && object.layer !== layer) continue;
      const [minX = 0, minY = 0, maxX = 0, maxY = 0] = object.extent;
      if (Math.max(maxX - minX, maxY - minY) < span / 512) continue;
      if (!intersects(object.extent, tile)) continue;
      const part = getIntersection(object.extent, clip);
      extend(content.extent, part);
      map.set(object.oid, part);
    }
    return isEmpty(content.extent) ? null : content;
  };
  return {grid, fetchTile, calls};
}

function entry(change: ObjectHistoryEntry['change'], layer: string | null, type = 'Line'): ObjectHistoryEntry {
  return {
    commit: {
      hash: 'a'.repeat(64),
      message: 'm',
      author: {id: 1, name: 'a', login: 'a'},
      time: '2026-12-01T00:00:00Z',
    },
    change,
    layer,
    blob: null,
    type,
  } as unknown as ObjectHistoryEntry;
}

describe('tra object ở chế độ tile', () => {
  it('oid đủ dạng UUID v4 mới hỏi máy chủ', () => {
    expect(isFullOid('3f2a9c10-7b1e-4d2a-9c55-0a1b2c3d4e5f')).toBe(true);
    expect(isFullOid(' 3F2A9C10-7B1E-4D2A-9C55-0A1B2C3D4E5F ')).toBe(true);
    expect(isFullOid('3f2a9c10')).toBe(false);
    expect(isFullOid('3f2a9c10-7b1e-1d2a-9c55-0a1b2c3d4e5f')).toBe(false);
  });

  it('trạng thái object lấy từ dòng lịch sử mới nhất; bị xóa hoặc chưa từng có thì null', () => {
    expect(latestObjectState([entry('move', 'DUONG', 'LWPolyline'), entry('add', 'NHA')])).toEqual({
      layer: 'DUONG',
      type: 'LWPolyline',
    });
    expect(latestObjectState([entry('delete', 'NHA'), entry('add', 'NHA')])).toBeNull();
    expect(latestObjectState([])).toBeNull();
  });

  it('mức dò là mức mịn nhất mà khung nằm gọn trong 2 × 2 ô', () => {
    const grid = modelTileGrid();
    // Cạnh 1.000 đơn vị: ô 1.024 (z = 10) phủ trong 2 × 2 ô; ô 512 thì không.
    expect(probeZoom(grid, [100, 100, 1100, 1100])).toBe(10);
  });
});

describe('tìm vị trí object trong layer lớn bằng ô tile', () => {
  const drawing: Extent = [0, 0, 100000, 100000];
  // Một object rất nhỏ (5 đơn vị) cạnh một đoạn của cùng layer, và một layer khác.
  const objects: FakeObject[] = [
    {oid: 'nho', layer: 'DUONG', extent: [70000, 30000, 70005, 30004]},
    {oid: 'dai', layer: 'DUONG', extent: [69000, 29000, 71000, 31000]},
    {oid: 'goc', layer: 'DUONG', extent: [0, 0, 2000, 100]},
    {oid: 'khac', layer: 'NHA', extent: [10000, 10000, 90000, 90000]},
  ];

  it('object lớn thấy ngay ở mức thô; chỉ xin ô của đúng layer', async () => {
    const server = fakeServer(objects);
    const found = await locateInTiles(server.grid, drawing, 'dai', 'DUONG', server.fetchTile);
    expect(found).toEqual([69000, 29000, 71000, 31000]);
    expect(server.calls.every(call => call.layer === 'DUONG')).toBe(true);
  });

  it('object nhỏ bị bỏ ở mức thô: xuống mức mịn hơn tới khi thấy', async () => {
    const server = fakeServer(objects);
    const found = await locateInTiles(server.grid, drawing, 'nho', 'DUONG', server.fetchTile);
    expect(found).toEqual([70000, 30000, 70005, 30004]);
    expect(server.calls.length).toBeLessThanOrEqual(160);
  });

  it('oid không có trong layer: hết giới hạn ô thì trả null', async () => {
    const server = fakeServer(objects);
    const found = await locateInTiles(server.grid, drawing, 'khac', 'DUONG', server.fetchTile, 40);
    expect(found).toBeNull();
    expect(server.calls.length).toBeLessThanOrEqual(40);
  });

  it('layer dày đặc và object rất nhỏ: dừng ở giới hạn ô thay vì xin vô hạn', async () => {
    const dense: FakeObject[] = [{oid: 'nho', layer: 'DUONG', extent: [70000, 30000, 70001, 30001]}];
    for (let index = 0; index < 100; index += 1) {
      dense.push({oid: `d${index}`, layer: 'DUONG', extent: [index * 1000, 0, index * 1000 + 1000, 100000]});
    }
    const server = fakeServer(dense);
    const found = await locateInTiles(server.grid, drawing, 'nho', 'DUONG', server.fetchTile);
    expect(found).toBeNull();
    expect(server.calls.length).toBeLessThanOrEqual(160);
  });
});
