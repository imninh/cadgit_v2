import {describe, expect, it} from 'vitest';

import {
  TILE_OBJECT_THRESHOLD,
  forcedTileMode,
  modelResolution,
  modelTileGrid,
  modelTileY,
  pickTileUrl,
  rasterUrl,
  shouldUseTiles,
  tileUrl,
  totalObjects,
  withAlpha,
} from './tileMode';

describe('che do tile', () => {
  it('nguong 20.000 object; ?tiles=1 / ?tiles=0 ep che do', () => {
    expect(TILE_OBJECT_THRESHOLD).toBe(20_000);
    expect(shouldUseTiles(20_000, null)).toBe(false);
    expect(shouldUseTiles(20_001, null)).toBe(true);
    expect(shouldUseTiles(10, forcedTileMode('?tiles=1'))).toBe(true);
    expect(shouldUseTiles(50_000, forcedTileMode('?tiles=0'))).toBe(false);
    expect(forcedTileMode('?tiles=yes')).toBeNull();
    expect(forcedTileMode('')).toBeNull();
  });

  it('tong object theo bang layer', () => {
    expect(totalObjects([{objectCount: 3}, {objectCount: 4}])).toBe(7);
    expect(totalObjects([])).toBe(0);
  });

  it('luoi mo hinh: canh o 2^(20-z), o 512 px, y cua OpenLayers lat sang y cua spec', () => {
    expect(modelResolution(0)).toBe(2 ** 20 / 512);
    expect(modelResolution(20)).toBe(1 / 512);
    const grid = modelTileGrid();
    // Điểm (10, 10) ở z=10 (cạnh 1024) thuộc ô spec (0, 0).
    const coord = grid.getTileCoordForCoordAndZ([10, 10], 10);
    expect(coord[1]).toBe(0);
    expect(modelTileY(coord[2] as number)).toBe(0);
    // Điểm (10, -10) thuộc ô spec (0, -1).
    const below = grid.getTileCoordForCoordAndZ([10, -10], 10);
    expect(modelTileY(below[2] as number)).toBe(-1);
    // Khung ô OpenLayers khớp khung của spec [x*S, (x+1)*S) × [y*S, (y+1)*S).
    const extent = grid.getTileCoordExtent(coord);
    expect(extent).toEqual([0, 0, 1024, 1024]);
  });

  it('duong dan o: qua /api/v1, ma hoa ten, them crs khi co nen', () => {
    expect(tileUrl('chu', 'kho a', {z: 3, x: -1, y: 2}, {ref: 'main', crs: 'model'})).toBe(
      '/api/v1/repos/chu/kho%20a/tiles/3/-1/2?ref=main',
    );
    expect(tileUrl('chu', 'k', {z: 1, x: 0, y: 1}, {ref: 'main', crs: 'EPSG:3857'})).toBe(
      '/api/v1/repos/chu/k/tiles/1/0/1?ref=main&crs=EPSG%3A3857',
    );
  });

  it('o vector va o anh: ref la ma bam commit, kem khoa cache k; o anh co theme', () => {
    const commit = 'c'.repeat(64);
    const options = {ref: commit, crs: 'model', layers: 'NHA,DUONG', k: 'khoa1'} as const;
    expect(tileUrl('chu', 'k', {z: 9, x: 1, y: 2}, options)).toBe(
      `/api/v1/repos/chu/k/tiles/9/1/2?ref=${commit}&layers=NHA%2CDUONG&k=khoa1`,
    );
    expect(rasterUrl('chu', 'k', {z: 8, x: -1, y: 0}, {...options, layers: undefined, theme: 'dark'})).toBe(
      `/api/v1/repos/chu/k/raster/8/-1/0?ref=${commit}&k=khoa1&theme=dark`,
    );
  });

  it('o anh sang o vector cung cho de do object: bo theme, them small=point, giu moi thu khac', () => {
    const options = {ref: 'c'.repeat(64), crs: 'EPSG:3857', layers: 'NHÀ,DUONG', k: 'khoa1'} as const;
    const coord = {z: 8, x: 200, y: 113};
    expect(pickTileUrl(rasterUrl('chu', 'k', coord, {...options, theme: 'dark'}))).toBe(
      `${tileUrl('chu', 'k', coord, options)}&small=point`,
    );
    const model = {ref: 'main', crs: 'model'} as const;
    const below = {z: 8, x: -1, y: -2};
    expect(pickTileUrl(rasterUrl('raster', 'raster', below, {...model, theme: 'light'}))).toBe(
      '/api/v1/repos/raster/raster/tiles/8/-1/-2?ref=main&small=point',
    );
  });

  it('do duc tron vao mau', () => {
    expect(withAlpha('#FF8000', 0.5)).toEqual([255, 128, 0, 0.5]);
    expect(withAlpha('#abc', 1)).toEqual([170, 187, 204, 1]);
    expect(withAlpha('rgb(1, 2, 3)', 0.5)).toEqual([1, 2, 3, 0.5]);
  });
});
