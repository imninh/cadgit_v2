import {useState} from 'react';
import {act, fireEvent, screen, waitFor, within} from '@testing-library/react';
import type OlMap from 'ol/Map';
import TileLayer from 'ol/layer/Tile';
import VectorTileLayer from 'ol/layer/VectorTile';
import {beforeEach, describe, expect, it, vi} from 'vitest';

vi.mock('@primer/live-region-element', () => ({
  announce: vi.fn(() => ({cancel: () => {}})),
  announceFromElement: vi.fn(() => ({cancel: () => {}})),
  getLiveRegionContainer: vi.fn(() => document.body),
}));

vi.mock('./lib/highlightCanvas', () => ({paintHighlights: vi.fn()}));

import type {LayerSummary, Repo} from './api/client';
import {TileMapView} from './components/TileMapView';
import {DrawingTab} from './components/DrawingTab';
import {DISPLAY_PALETTE, EMPTY_DISPLAY, setLayerDisplay, type DisplaySettings} from './lib/displaySettings';
import {paintHighlights, type HighlightSpec} from './lib/highlightCanvas';
import {mockFetch, renderWithProviders, user, type MockRoute} from './testing';

/**
 * Ảnh khi nhìn xa, vector khi nhìn gần, bấm chọn trên ảnh. jsdom không
 * vẽ canvas nên test đọc thẳng cấu hình lớp OpenLayers và URL ô mà lớp đó xin.
 */

const COMMIT = 'c'.repeat(64);
const OID_A = '0a1b2c3d-0000-4000-8000-000000000001';
const OID_B = '1b2c3d4e-0000-4000-8000-000000000002';
const GEOREF = {epsg: 32648, originX: 580000, originY: 2320000, rotationDeg: 0, scale: 1};

const LAYERS = [
  {key: 'NHA', name: 'Nhà', props: {color: 'aci:1'}, objectCount: 30_000},
  {key: 'DUONG', name: 'Đường', props: {color: 'aci:3'}, objectCount: 20_000},
] as unknown as LayerSummary[];
const ALL = new Set(['NHA', 'DUONG']);

const feature = (oid: string, layer: string) => ({
  type: 'Feature',
  geometry: {type: 'LineString', coordinates: [[5000, 5000], [5010, 5010]]},
  properties: {oid, layer, type: 'Line', color: 'aci:5'},
});

/** Fixture `/map-info` trả khung theo WGS 84 (test có bản đồ nền). */
let url4326 = false;

interface Identified {
  tooMany: boolean;
  objects: Array<{oid: string; layer: string; kind: string; distance: number}>;
}

function routes(options: {vectorMinZoom?: number | null; identify?: Identified; mapInfoStatus?: number} = {}): MockRoute[] {
  const {vectorMinZoom = 9, identify = {tooMany: false, objects: []}, mapInfoStatus = 200} = options;
  return [
    {
      match: url => url.includes('/map-info'),
      status: mapInfoStatus,
      body:
        mapInfoStatus === 200
          ? {
              commit: COMMIT,
              objectCount: 50_000,
              bbox: url4326 ? [105, 20, 105.1, 20.1] : [0, 0, 10_000, 10_000],
              vectorMinZoom,
              cacheKey: 'khoa1',
            }
          : {error: {code: 'internal', message: 'loi'}},
    },
    {match: url => url.includes('/identify'), status: 200, body: identify},
    {
      match: url => url.includes('/features'),
      status: 200,
      body: {type: 'FeatureCollection', features: [feature(OID_A, 'NHA'), feature(OID_B, 'DUONG')]},
    },
    {match: url => url.includes('/tiles/') || url.includes('/raster/'), status: 204, body: null},
  ];
}
interface Setup {
  visible?: ReadonlySet<string>;
  display?: DisplaySettings;
  dark?: boolean;
  basemapOn?: boolean;
}

function renderMap(options: Setup = {}) {
  const mapRef: React.MutableRefObject<OlMap | null> = {current: null};
  const onSelect = vi.fn();
  const element = (props: Setup) => (
    <TileMapView
      owner="chu"
      repo="lon"
      refName="refs/heads/main"
      layers={LAYERS}
      visible={props.visible ?? ALL}
      selectedOid={null}
      hoveredOid={null}
      dark={props.dark ?? false}
      onSelect={onSelect}
      onHover={() => {}}
      mapRef={mapRef}
      basemapOn={props.basemapOn}
      georef={GEOREF}
      display={props.display}
    />
  );
  renderWithProviders(element(options));
  return {mapRef, onSelect};
}

async function layersOf(mapRef: {current: OlMap | null}) {
  await waitFor(() => {
    expect(mapRef.current?.getLayers().getArray().some(layer => layer instanceof VectorTileLayer)).toBe(true);
  });
  const all = (mapRef.current as OlMap).getLayers().getArray();
  const vector = all.find(layer => layer instanceof VectorTileLayer) as VectorTileLayer<any>;
  const image = all.find(layer => layer instanceof TileLayer && layer.getMinResolution() > 0) as TileLayer<any> | undefined;
  return {vector, image};
}

function urlAt(layer: {getSource(): any}, coord: [number, number, number]): string {
  const source = layer.getSource();
  return source.getTileUrlFunction()(coord, 1, source.getProjection());
}

const map = () => document.querySelector('[data-map-mode="tiles"]') as HTMLElement;

/** Đặt độ phân giải của view (toàn cảnh là 20 đơn vị một điểm ảnh, mức chuyển là 4). */
function zoomTo(mapRef: {current: OlMap | null}, resolution: number) {
  act(() => {
    (mapRef.current as OlMap).getView().setResolution(resolution);
  });
}

function click(mapRef: {current: OlMap | null}, coordinate: [number, number], type = 'singleclick') {
  act(() => {
    (mapRef.current as OlMap).dispatchEvent({type, coordinate, pixel: [100, 100]} as never);
  });
}

beforeEach(() => {
  url4326 = false;
  Element.prototype.scrollIntoView = vi.fn();
});

describe('chọn lớp theo vectorMinZoom', () => {
  it('gọi /map-info một lần; URL ô có mã băm commit và k, đúng lưới', async () => {
    const calls = mockFetch(routes());
    const {mapRef} = renderMap({dark: true});
    const {vector, image} = await layersOf(mapRef);
    expect(calls.filter(call => call.includes('/map-info'))).toEqual([
      'GET /api/v1/repos/chu/lon/map-info?ref=refs%2Fheads%2Fmain',
    ]);
    // Ô OpenLayers (0, -1) là ô (0, 0) của spec.
    expect(urlAt(vector, [9, 0, -1])).toBe(`/api/v1/repos/chu/lon/tiles/9/0/0?ref=${COMMIT}&k=khoa1`);
    expect(urlAt(image as TileLayer<any>, [8, 0, -1])).toBe(
      `/api/v1/repos/chu/lon/raster/8/0/0?ref=${COMMIT}&k=khoa1&theme=dark`,
    );
    // Hai lớp nối nhau đúng ở mức 9: độ phân giải 2^(20-9)/512 = 4.
    expect(vector.getMaxResolution()).toBe((image as TileLayer<any>).getMinResolution());
    expect(vector.getMaxResolution()).toBeCloseTo(4, 4);
  });

  it('nhìn xa là ảnh, phóng gần là vector; chỉ báo bằng chữ', async () => {
    mockFetch(routes());
    const {mapRef} = renderMap();
    await layersOf(mapRef);
    zoomTo(mapRef, 20);
    expect(map().dataset.mapView).toBe('raster');
    expect(screen.getByText(/^Đang xem: ảnh/)).toBeInTheDocument();
    zoomTo(mapRef, 4);
    expect(map().dataset.mapView).toBe('vector');
    // Ô vector chưa vẽ xong: màn hình còn là ảnh phóng to.
    expect(screen.getByText('Đang xem: ảnh (đang tải vector…)')).toBeInTheDocument();
    act(() => {
      mapRef.current?.dispatchEvent('rendercomplete');
    });
    expect(screen.getByText('Đang xem: vector')).toBeInTheDocument();
    act(() => {
      mapRef.current?.dispatchEvent('loadstart');
    });
    expect(screen.getByText('Đang xem: vector (đang tải…)')).toBeInTheDocument();
  });

  it('về lại ảnh trước khi ô vector vẽ xong: chỉ báo theo ảnh, không bị lượt chờ cũ đổi', async () => {
    mockFetch(routes());
    const {mapRef} = renderMap();
    const {image} = await layersOf(mapRef);
    zoomTo(mapRef, 20);
    zoomTo(mapRef, 4);
    expect(image?.getMinResolution()).toBe(0);
    zoomTo(mapRef, 20);
    expect(image?.getMinResolution()).toBeCloseTo(4, 4);
    act(() => {
      mapRef.current?.dispatchEvent('rendercomplete');
    });
    expect(screen.getByText(/^Đang xem: ảnh/)).toBeInTheDocument();
  });

  it('sang vector thì hủy ô ảnh đang tải và không xin thêm; về lại ảnh thì xin lại', async () => {
    mockFetch(routes());
    const {mapRef} = renderMap();
    const {image} = await layersOf(mapRef);
    zoomTo(mapRef, 20);
    const signals: AbortSignal[] = [];
    vi.stubGlobal('fetch', (_url: string, init: RequestInit) => {
      const signal = init.signal as AbortSignal;
      signals.push(signal);
      return new Promise((_resolve, reject) => {
        signal.addEventListener('abort', () => {
          reject(new DOMException('huy', 'AbortError'));
        });
      });
    });
    const source = (image as TileLayer<any>).getSource();
    const load = (x: number) => {
      const tile = source.getTile(8, x, -1, 1, source.getProjection());
      tile.load();
      return tile;
    };
    const running = load(0);
    expect(signals).toHaveLength(1);
    const keyBefore = source.getKey();
    zoomTo(mapRef, 4);
    expect(signals[0]?.aborted).toBe(true);
    await waitFor(() => {
      expect(running.getState()).toBe(3);
    });
    expect(load(1).getState()).toBe(3);
    expect(signals).toHaveLength(1);
    // Hủy không phải lỗi mạng: không báo lỗi tải ô.
    expect(screen.queryByText(/ô bản đồ/)).toBeNull();
    zoomTo(mapRef, 20);
    expect(source.getKey()).not.toBe(keyBefore);
    load(0);
    expect(signals).toHaveLength(2);
    vi.unstubAllGlobals();
  });

  it('có bản đồ nền: hỏi theo WGS 84, ô theo EPSG:3857', async () => {
    url4326 = true;
    const calls = mockFetch(routes({vectorMinZoom: 14}));
    const {mapRef} = renderMap({basemapOn: true});
    const {vector, image} = await layersOf(mapRef);
    expect(calls.some(call => call.includes('/map-info?ref=refs%2Fheads%2Fmain&crs=EPSG%3A4326'))).toBe(true);
    expect(urlAt(vector, [14, 3, 5])).toContain(`/tiles/14/3/5?ref=${COMMIT}&crs=EPSG%3A3857&k=khoa1`);
    expect(urlAt(image as TileLayer<any>, [13, 3, 5])).toContain('/raster/13/3/5?');
    const [lon] = (mapRef.current as OlMap).getView().getCenter() as [number, number];
    expect(lon / 111319.49).toBeCloseTo(105.05, 3);
  });

  it('bộ lọc label áp cho ảnh; tắt hết thì ẩn lớp ảnh', async () => {
    mockFetch(routes());
    const some = renderMap({visible: new Set(['DUONG'])});
    const {image} = await layersOf(some.mapRef);
    expect(urlAt(image as TileLayer<any>, [8, 0, -1])).toContain('layers=DUONG');
    expect((image as TileLayer<any>).getVisible()).toBe(true);
    const none = renderMap({visible: new Set()});
    expect((await layersOf(none.mapRef)).image?.getVisible()).toBe(false);
  });

  it('tùy chỉnh màu: vector ở mọi mức; độ mờ chung: áp lên lớp ảnh', async () => {
    mockFetch(routes());
    const colored = renderMap({display: setLayerDisplay(EMPTY_DISPLAY, 'NHA', {color: DISPLAY_PALETTE[0]})});
    const custom = await layersOf(colored.mapRef);
    expect(custom.vector.getMaxResolution()).toBe(Infinity);
    expect(custom.image?.getVisible()).toBe(false);
    zoomTo(colored.mapRef, 20);
    expect(map().dataset.mapView).toBe('vector');
    expect(screen.getByText('Đang xem: vector (do tùy chỉnh hiển thị)')).toBeInTheDocument();

    let faded: DisplaySettings = EMPTY_DISPLAY;
    for (const key of ALL) faded = setLayerDisplay(faded, key, {opacity: 50});
    const dim = await layersOf(renderMap({display: faded}).mapRef);
    expect(dim.image?.getVisible()).toBe(true);
    expect(dim.image?.getOpacity()).toBe(0.5);
  });

  it('vectorMinZoom null: không có lớp ảnh, không gọi /raster', async () => {
    const calls = mockFetch(routes({vectorMinZoom: null}));
    const {mapRef} = renderMap();
    const {vector, image} = await layersOf(mapRef);
    expect(image).toBeUndefined();
    expect(vector.getMaxResolution()).toBe(Infinity);
    zoomTo(mapRef, 20);
    expect(map().dataset.mapView).toBe('vector');
    expect(screen.queryByText(/^Đang xem:/)).toBeNull();
    expect(calls.some(call => call.includes('/raster/'))).toBe(false);
  });

  it('/map-info lỗi: báo rõ và vẽ vector theo tên nhánh như trước, không tải /features; thử lại được thì co khung', async () => {
    const calls = mockFetch(routes({mapInfoStatus: 500}));
    const {mapRef} = renderMap();
    const {vector, image} = await layersOf(mapRef);
    expect(image).toBeUndefined();
    expect(urlAt(vector, [9, 0, -1])).toBe('/api/v1/repos/chu/lon/tiles/9/0/0?ref=refs%2Fheads%2Fmain');
    expect(screen.getByText(/Không lấy được thông tin bản đồ/)).toBeInTheDocument();
    expect(calls.some(call => call.includes('/features') || call.includes('/tiles/'))).toBe(false);

    mockFetch(routes());
    await user.click(screen.getByRole('button', {name: 'Thử lại'}));
    await waitFor(() => {
      expect(screen.queryByText(/Không lấy được thông tin bản đồ/)).toBeNull();
      expect((mapRef.current as OlMap).getView().getCenter()).toEqual([5000, 5000]);
    });
  });
});

describe('bấm chọn trên ảnh', () => {
  const hit = (oid: string, layer: string, distance: number) => ({oid, layer, kind: 'Line', distance});

  async function clickOn(identify: Identified, setup: Setup = {}) {
    const calls = mockFetch(routes({identify}));
    const view = renderMap(setup);
    await layersOf(view.mapRef);
    zoomTo(view.mapRef, 20);
    click(view.mapRef, [5000, 5000]);
    return {...view, calls};
  }

  it('một kết quả: chọn object đó và lấy hình của riêng nó', async () => {
    const {onSelect, calls} = await clickOn({tooMany: false, objects: [hit(OID_A, 'NHA', 3)]});
    await waitFor(() => {
      expect(onSelect).toHaveBeenLastCalledWith(expect.objectContaining({oid: OID_A, layerName: 'Nhà', entityType: 'Line'}));
    });
    // 4 điểm ảnh × 20 đơn vị một điểm ảnh.
    expect(calls).toContain(`GET /api/v1/repos/chu/lon/identify?ref=${COMMIT}&x=5000&y=5000&tolerance=80`);
    expect(calls).toContain(
      `GET /api/v1/repos/chu/lon/features?ref=${COMMIT}&layers=NHA&bbox=4900%2C4900%2C5100%2C5100`,
    );
    expect(screen.queryByRole('group', {name: 'Các object ở chỗ vừa bấm'})).toBeNull();
  });

  it('nhiều kết quả: chọn cái gần nhất, và cho chọn cái khác trong danh sách', async () => {
    const {onSelect} = await clickOn({tooMany: false, objects: [hit(OID_A, 'NHA', 1), hit(OID_B, 'DUONG', 2)]});
    const list = await screen.findByRole('group', {name: 'Các object ở chỗ vừa bấm'});
    expect(onSelect).toHaveBeenCalledWith(expect.objectContaining({oid: OID_A}));
    expect(within(list).getByText('2 object ở đây')).toBeInTheDocument();
    expect(within(list).getAllByRole('option')).toHaveLength(2);
    await user.click(within(list).getByText(/Đường/));
    expect(onSelect).toHaveBeenLastCalledWith(expect.objectContaining({oid: OID_B, layerKey: 'DUONG'}));
    expect(map()).toHaveFocus();
    expect(screen.queryByRole('group', {name: 'Các object ở chỗ vừa bấm'})).toBeNull();
  });

  it('danh sách ghi tên layer; layer không có trong bảng thì ghi khóa', async () => {
    await clickOn({tooMany: false, objects: [hit(OID_A, 'NHA', 1), hit(OID_B, 'THOáT NướC', 2)]});
    const list = await screen.findByRole('group', {name: 'Các object ở chỗ vừa bấm'});
    const [first, second] = within(list).getAllByRole('option');
    expect(first).toHaveTextContent('Line · Nhà');
    expect(first).not.toHaveTextContent('NHA');
    expect(second).toHaveTextContent('Line · THOáT NướC');
  });

  it('tooMany: nhắc phóng gần hơn, bỏ chọn', async () => {
    const {onSelect, calls} = await clickOn({tooMany: true, objects: []});
    expect(await screen.findByText('Chỗ này có quá nhiều object. Hãy phóng gần hơn rồi bấm lại.')).toBeInTheDocument();
    expect(onSelect).toHaveBeenLastCalledWith(null);
    expect(calls.some(call => call.includes('/features'))).toBe(false);
  });

  it('không có gì: bỏ chọn, không có lời nhắc', async () => {
    const {onSelect} = await clickOn({tooMany: false, objects: []});
    await waitFor(() => {
      expect(onSelect).toHaveBeenLastCalledWith(null);
    });
    expect(screen.queryByText(/quá nhiều object/)).toBeNull();
    expect(screen.queryByText('Đang tìm object ở chỗ vừa bấm…')).toBeNull();
  });

  it('chỉ hỏi các label đang hiện; đang xem vector thì không gọi /identify', async () => {
    const {calls, mapRef} = await clickOn({tooMany: false, objects: []}, {visible: new Set(['NHA'])});
    await waitFor(() => {
      expect(calls.some(call => call.includes('/identify') && call.includes('layers=NHA'))).toBe(true);
    });
    const before = calls.filter(call => call.includes('/identify')).length;
    zoomTo(mapRef, 1);
    click(mapRef, [5000, 5000]);
    click(mapRef, [5000, 5000], 'click');
    expect(calls.filter(call => call.includes('/identify'))).toHaveLength(before);
  });
});

// ------------------------------------------------------------ ô ảnh thưa

function varint(value: number): number[] {
  const out: number[] = [];
  let rest = value;
  while (rest > 127) {
    out.push((rest % 128) + 128);
    rest = Math.floor(rest / 128);
  }
  return [...out, rest];
}
const field = (tag: number, bytes: readonly number[]): number[] => [tag * 8 + 2, ...varint(bytes.length), ...bytes];
const text = (value: string): number[] => [...new TextEncoder().encode(value)];
const zigzag = (value: number): number => (value < 0 ? -value * 2 - 1 : value * 2);

interface Segment {
  readonly oid: string;
  readonly layer: string;
  /** Hai đầu theo tọa độ bản vẽ; ô là 7/0/0, cạnh 8.192 đơn vị. */
  readonly from: readonly [number, number];
  readonly to: readonly [number, number];
}

/** Ô MVT 7/0/0 của các đoạn thẳng, mã hóa tay theo đặc tả Mapbox Vector Tile 2. */
function encodeTile(segments: readonly Segment[]): Uint8Array {
  const local = ([x, y]: readonly [number, number]): [number, number] => [x / 2, (8192 - y) / 2];
  const values = segments.flatMap(({oid, layer}) => [oid, layer]);
  const features = segments.map(({from, to}, index) => {
    const [x0, y0] = local(from);
    const [x1, y1] = local(to);
    const geometry = [9, zigzag(x0), zigzag(y0), 10, zigzag(x1 - x0), zigzag(y1 - y0)];
    const tags = [0, index * 2, 1, index * 2 + 1, 2, values.length];
    return field(2, [...field(2, tags.flatMap(varint)), 3 * 8, 2, ...field(4, geometry.flatMap(varint))]);
  });
  return Uint8Array.from(
    field(3, [
      15 * 8, 2,
      ...field(1, text('objects')),
      ...features.flat(),
      ...['oid', 'layer', 'kind'].flatMap(key => field(3, text(key))),
      ...[...values, 'Line'].flatMap(value => field(4, field(1, text(value)))),
      5 * 8, ...varint(4096),
    ]),
  );
}

describe('rê chuột và bấm trên ô ảnh thưa', () => {
  const A: Segment = {oid: OID_A, layer: 'NHA', from: [4000, 5000], to: [6000, 5000]};
  const B: Segment = {oid: OID_B, layer: 'DUONG', from: [4000, 1000], to: [6000, 1000]};
  const wait = (ms: number) => act(() => new Promise<void>(resolve => setTimeout(resolve, ms)));

  interface Sparse extends Setup {
    /** Header `Cadgit-Object-Count` của ô ảnh; `null` là không có. */
    count?: string | null;
    segments?: readonly Segment[];
    /** Số lần đầu máy chủ trả lỗi cho ô vector. */
    failures?: number;
    flagged?: ReadonlySet<string>;
    identify?: Identified;
    /** Số byte thừa thêm vào ô vector, để ô quá nặng. */
    padding?: number;
  }

  /** Bản đồ đang xem ảnh, ô ảnh 7/0/0 đã tải. Cha giữ object đang rê như `DrawingTab`. */
  async function openSparse({count = '2', segments = [A, B], failures = 0, flagged, identify, padding = 0, ...setup}: Sparse = {}) {
    const calls = mockFetch(routes({identify}));
    const requests = (part: string) => calls.filter(call => call.includes(part)).length;
    const plain = global.fetch;
    global.fetch = (async (input: unknown, init?: RequestInit) => {
      const url = String(input);
      if (url.includes('/raster/')) {
        calls.push(`GET ${url}`);
        return new Response(null, {status: 204, headers: count === null ? {} : {'Cadgit-Object-Count': count}});
      }
      if (url.includes('small=point')) {
        calls.push(`GET ${url}`);
        if (requests('small=point') <= failures) return new Response(null, {status: 500});
        return new Response(Uint8Array.from([...encodeTile(segments), ...new Uint8Array(padding)]), {status: 200});
      }
      return plain(input as RequestInfo, init);
    }) as typeof fetch;

    const mapRef: React.MutableRefObject<OlMap | null> = {current: null};
    const onSelect = vi.fn();
    const onHover = vi.fn();
    let setVisible: (visible: ReadonlySet<string>) => void = () => {};
    function Parent() {
      const [hovered, setHovered] = useState<string | null>(null);
      const [visible, changeVisible] = useState<ReadonlySet<string>>(setup.visible ?? ALL);
      setVisible = changeVisible;
      return (
        <TileMapView
          owner="chu"
          repo="lon"
          refName="refs/heads/main"
          layers={LAYERS}
          visible={visible}
          selectedOid={null}
          hoveredOid={hovered}
          dark={false}
          onSelect={onSelect}
          onHover={info => {
            onHover(info);
            setHovered(info?.oid ?? null);
          }}
          mapRef={mapRef}
          georef={GEOREF}
          flaggedOids={flagged}
        />
      );
    }
    renderWithProviders(<Parent />);
    const {image} = await layersOf(mapRef);
    zoomTo(mapRef, 20);
    const source = (image as TileLayer<any>).getSource();
    const loadImage = async () => {
      source.getTile(7, 0, -1, 1, source.getProjection()).load();
      await wait(0);
    };
    await loadImage();
    /** Rê tới một điểm rồi đợi qua một khung hình. */
    const hover = async (coordinate: [number, number], pointerType = 'mouse') => {
      act(() => {
        const originalEvent = {clientX: 100, clientY: 100, pointerType};
        mapRef.current?.dispatchEvent({type: 'pointermove', coordinate, pixel: [100, 100], originalEvent} as never);
      });
      await wait(30);
    };
    return {mapRef, calls, onSelect, onHover, hover, loadImage, requests, show: (next: ReadonlySet<string>) => {
      act(() => {
        setVisible(next);
      });
    }};
  }
  const lastSpecs = () => vi.mocked(paintHighlights).mock.lastCall?.[2] as readonly HighlightSpec[];

  it('dừng con trỏ: tải ô một lần, hiện chú thích; rê tiếp và bấm trúng không hỏi thêm', async () => {
    const {calls, hover, requests, onHover, onSelect, mapRef} = await openSparse();
    await hover([5000, 5010]);
    expect(requests('small=point')).toBe(0);
    expect(screen.queryByRole('tooltip')).toBeNull();
    expect(await screen.findByRole('tooltip')).toHaveTextContent('Line · Nhà');
    expect(calls).toContain(`GET /api/v1/repos/chu/lon/tiles/7/0/0?ref=${COMMIT}&k=khoa1&small=point`);
    expect(onHover).toHaveBeenLastCalledWith(expect.objectContaining({oid: OID_A}));
    // Phần trong ô của object đang rê được viền.
    await waitFor(() => {
      expect(lastSpecs()).toHaveLength(1);
    });
    expect(lastSpecs()[0]?.feature.getGeometry()?.getExtent()).toEqual([4000, 5000, 6000, 5000]);

    await hover([5000, 1010]);
    expect(screen.getByRole('tooltip')).toHaveTextContent('Line · Đường');
    await hover([5000, 3000]);
    expect(screen.queryByRole('tooltip')).toBeNull();
    expect(onHover).toHaveBeenLastCalledWith(null);
    expect(requests('small=point')).toBe(1);

    click(mapRef, [5000, 5010]);
    expect(onSelect).toHaveBeenLastCalledWith(expect.objectContaining({oid: OID_A, layerName: 'Nhà'}));
    expect(requests('/identify')).toBe(0);
    await waitFor(() => {
      expect(requests('/features')).toBe(1);
    });
  });

  it('nhiều object ở một chỗ: chọn cái gần nhất, danh sách tối đa 10', async () => {
    const segments = Array.from({length: 12}, (_, i): Segment => ({
      oid: `${String(i).padStart(8, '0')}-0000-4000-8000-000000000001`,
      layer: 'NHA',
      from: [4000, 5000 + i * 2],
      to: [6000, 5000 + i * 2],
    }));
    const {hover, mapRef, onSelect, requests} = await openSparse({count: '12', segments});
    await hover([5000, 5000]);
    await screen.findByRole('tooltip');
    click(mapRef, [5000, 5000]);
    expect(onSelect).toHaveBeenLastCalledWith(expect.objectContaining({oid: segments[0]?.oid}));
    const list = await screen.findByRole('group', {name: 'Các object ở chỗ vừa bấm'});
    expect(within(list).getAllByRole('option')).toHaveLength(10);
    expect(requests('/identify')).toBe(0);
  });

  it('rời bản đồ trước khi hết 150 ms: không có yêu cầu nào', async () => {
    const {hover, requests} = await openSparse();
    await hover([5000, 5010]);
    fireEvent.pointerLeave(map());
    await wait(250);
    expect(requests('small=point')).toBe(0);
  });

  it('ô không có object nào: bấm thì bỏ chọn, không hỏi máy chủ', async () => {
    const {hover, mapRef, onSelect, requests} = await openSparse({count: '0'});
    await hover([5000, 5010]);
    await wait(250);
    click(mapRef, [5000, 5010]);
    expect(onSelect).toHaveBeenLastCalledWith(null);
    expect(requests('small=point') + requests('/identify')).toBe(0);
  });

  it.each([
    ['ô dày', '1001'],
    ['không có header', null],
  ])('%s: rê chuột không tải gì, bấm thì hỏi /identify', async (_name, count) => {
    const {hover, mapRef, requests} = await openSparse({count});
    await hover([5000, 5010]);
    await wait(250);
    expect(requests('small=point')).toBe(0);
    click(mapRef, [5000, 5010]);
    expect(requests('/identify')).toBe(1);
  });

  it('màn hình cảm ứng: không tải ô, chạm thì hỏi /identify', async () => {
    const {hover, mapRef, requests} = await openSparse();
    await hover([5000, 5010], 'touch');
    await wait(250);
    expect(requests('small=point')).toBe(0);
    click(mapRef, [5000, 5010]);
    expect(requests('/identify')).toBe(1);
  });

  it('ô đã tải nhưng không trúng gì: vẫn hỏi /identify', async () => {
    const {hover, mapRef, requests} = await openSparse();
    await hover([5000, 5010]);
    await screen.findByRole('tooltip');
    click(mapRef, [5000, 3000]);
    expect(requests('/identify')).toBe(1);
  });

  it('ô tải lỗi: rê sang ô khác không cần tải rồi quay lại thì thử lại', async () => {
    const {hover, requests} = await openSparse({failures: 1});
    await hover([5000, 5010]);
    await wait(250);
    expect(requests('small=point')).toBe(1);
    await hover([5000, 5011]);
    await wait(250);
    expect(requests('small=point')).toBe(1);
    // Ô 7/1/0 chưa tải ảnh nên không biết số object.
    await hover([9000, 5000]);
    await hover([5000, 5010]);
    expect(await screen.findByRole('tooltip')).toHaveTextContent('Line · Nhà');
    expect(requests('small=point')).toBe(2);
  });

  it('đổi label đang hiện: không dùng lại hình cũ, tải ô của bộ label mới', async () => {
    const {calls, hover, loadImage, mapRef, requests, show} = await openSparse();
    await hover([5000, 5010]);
    await screen.findByRole('tooltip');
    show(new Set(['DUONG']));
    await hover([5000, 5010]);
    expect(screen.queryByRole('tooltip')).toBeNull();
    // Ô ảnh mới chưa tải xong nên chưa biết số object: bấm thì hỏi máy chủ, đúng label đang hiện.
    click(mapRef, [5000, 5010]);
    expect(calls.filter(call => call.includes('/identify')).every(call => call.includes('layers=DUONG'))).toBe(true);
    expect(requests('/identify')).toBe(1);
    await loadImage();
    await hover([5000, 1010]);
    expect(await screen.findByRole('tooltip')).toHaveTextContent('Line · Đường');
    expect(calls.filter(call => call.includes('small=point') && call.includes('layers=DUONG'))).toHaveLength(1);
  });

  it('khối chèn: rê vào một phần thì tô sáng mọi phần trong ô; khối nhỏ thì một vòng quanh cả khối', async () => {
    const part = (from: [number, number], to: [number, number], oid = OID_A): Segment => ({oid, layer: 'NHA', from, to});
    const {hover} = await openSparse({
      segments: [
        part([4000, 5000], [6000, 5000]),
        part([1000, 7000], [3000, 7000]),
        part([5000, 1000], [5100, 1000], OID_B),
        part([5000, 1100], [5100, 1100], OID_B),
      ],
    });
    await hover([5000, 5010]);
    await screen.findByRole('tooltip');
    await waitFor(() => {
      expect(lastSpecs().map(spec => spec.feature.getGeometry()?.getExtent())).toEqual([
        [4000, 5000, 6000, 5000],
        [1000, 7000, 3000, 7000],
      ]);
    });
    await hover([5050, 1000]);
    await waitFor(() => {
      expect(lastSpecs()).toHaveLength(1);
    });
    const ring = lastSpecs()[0]?.feature.getGeometry();
    expect(ring?.getType()).toBe('Polygon');
    const [minX = 0, minY = 0, maxX = 0, maxY = 0] = ring?.getExtent() ?? [];
    expect([(minX + maxX) / 2, (minY + maxY) / 2].map(Math.round)).toEqual([5050, 1050]);
  });

  it('ô ít object nhưng quá nặng: tải một lần rồi thôi, bấm thì hỏi /identify', async () => {
    const identify = {tooMany: false, objects: [{oid: OID_A, layer: 'NHA', kind: 'BlockReference', distance: 0}]};
    const {hover, requests, onSelect, mapRef} = await openSparse({padding: 2_000_000, identify});
    await hover([5000, 5010]);
    await waitFor(() => {
      expect(requests('small=point')).toBe(1);
    });
    await wait(200);
    await hover([5000, 5000]);
    await wait(200);
    expect(requests('small=point')).toBe(1);
    expect(screen.queryByRole('tooltip')).toBeNull();
    click(mapRef, [5000, 5000]);
    await waitFor(() => {
      expect(onSelect).toHaveBeenLastCalledWith(expect.objectContaining({oid: OID_A}));
    });
    expect(requests('/identify')).toBe(1);
  });

  it('object cần xem lại vẫn không được đánh dấu trên ảnh', async () => {
    const {hover} = await openSparse({flagged: new Set([OID_A, OID_B])});
    expect(screen.getByText(/chỉ được đánh dấu trên bản đồ khi phóng gần hơn/)).toBeInTheDocument();
    await hover([5000, 5010]);
    await screen.findByRole('tooltip');
    await waitFor(() => {
      expect(lastSpecs()).toHaveLength(1);
    });
    expect(lastSpecs()[0]?.marker).toBeUndefined();
  });
});

describe('bản vẽ nhỏ', () => {
  it('không gọi /map-info, /raster hay /tiles', async () => {
    const author = {id: 1, name: 'a', login: 'a'};
    const calls = mockFetch([
      {
        match: url => url.endsWith('/branches'),
        status: 200,
        body: [
          {name: 'refs/heads/main', isDefault: true, commit: {hash: COMMIT, message: 'c', author, time: '2026-11-01T00:00:00Z'}},
        ],
      },
      {match: url => url.includes('/layers'), status: 200, body: LAYERS.map(layer => ({...layer, objectCount: 1}))},
      {match: url => url.includes('/impact-flags'), status: 200, body: {flags: []}},
      {match: url => url.includes('/subscriptions'), status: 200, body: {items: []}},
      {
        match: url => url.includes('/stats'),
        status: 200,
        body: {objectCount: 2, layerCount: 2, commitCount: 1, objectTypes: [], contributors: []},
      },
      ...routes(),
    ]);
    const repo = {id: 1, owner: {id: 1, login: 'chu', kind: 'user'}, name: 'nho', units: 'm', description: ''} as unknown as Repo;
    renderWithProviders(
      <DrawingTab owner="chu" repo={repo} branchParam={null} defaultBranch="refs/heads/main" myPermission="read" />,
    );
    await waitFor(() => {
      expect(document.querySelector('.cadgit-map')).not.toBeNull();
    });
    expect(document.querySelector('[data-map-mode="tiles"]')).toBeNull();
    expect(calls.some(call => /\/(map-info|raster|tiles)/.test(call))).toBe(false);
  });
});
