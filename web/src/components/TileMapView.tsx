import {useEffect, useRef, useState} from 'react';
import {Box, Button, Text} from '@primer/react';
import GeoJSON from 'ol/format/GeoJSON';
import MVT from 'ol/format/MVT';
import OlMap from 'ol/Map';
import type MapBrowserEvent from 'ol/MapBrowserEvent';
import View from 'ol/View';
import Feature, {type FeatureLike} from 'ol/Feature';
import type ImageTile from 'ol/ImageTile';
import {defaults as defaultControls} from 'ol/control';
import Circle from 'ol/geom/Circle';
import type {Geometry} from 'ol/geom';
import {fromCircle as circlePolygon} from 'ol/geom/Polygon';
import TileLayer from 'ol/layer/Tile';
import VectorTileLayer from 'ol/layer/VectorTile';
import {get as getProjection, transformExtent} from 'ol/proj';
import RenderFeature, {toFeature} from 'ol/render/Feature';
import TileImage from 'ol/source/TileImage';
import VectorTileSource from 'ol/source/VectorTile';
import type {Style} from 'ol/style';
import TileState from 'ol/TileState';
import {unByKey} from 'ol/Observable';
import type {EventsKey} from 'ol/events';
import type VectorTile from 'ol/VectorTile';
import {createXYZ} from 'ol/tilegrid';
import type TileGrid from 'ol/tilegrid/TileGrid';
import {buffer as bufferExtent, extend as extendExtent, createEmpty, getCenter, getHeight, getWidth, isEmpty, type Extent} from 'ol/extent';

import {api, type FeatureCollection, type IdentifyResult, type LayerSummary} from '../api/client';
import {useMapInfo} from '../api/queries';
import {useT} from '../i18n';
import {FALLBACK_STROKE} from '../lib/aciPalette';
import {
  EMPTY_DISPLAY,
  effectiveLayerColor,
  isFeatureShown,
  isTextType,
  layerOpacity,
  type DisplaySettings,
} from '../lib/displaySettings';
import {paintHighlights, type HighlightSpec} from '../lib/highlightCanvas';
import {createRafThrottle} from '../lib/hoverScheduler';
import {MODEL_PROJECTION, fitTargetOf} from '../lib/modelProjection';
import {objectRowFromProperties} from '../lib/objectList';
import {
  IDENTIFY_PIXELS,
  identifyQuery,
  layersParam,
  rasterPresentation,
  switchResolution,
  visibleLayerKeys,
  type MapCrs,
} from '../lib/rasterMode';
import {
  MAX_TILE_ZOOM,
  TILE_PIXELS,
  modelTileGrid,
  modelTileY,
  pickTileUrl,
  rasterUrl,
  tileUrl,
  type TileUrlOptions,
} from '../lib/tileMode';
import {TextLayer, textContentOf, textsInTiles, type PointItem, type TextContent} from '../lib/textLayer';
import type {TextItem} from '../lib/textLayout';
import {PICK_TILE_BYTES, PickTiles, readUpTo, type TileCoord} from '../lib/pickTiles';
import {TILE_PICK_PIXELS, isOnStroke, pickAllInTile, pickInTile} from '../lib/tilePick';
import {tileFeatureStyle, tileObjectColor, tileStyleKey} from '../lib/tileStyle';
import {
  LAYER_LOAD_BUDGET,
  fetchObjectState,
  locateInTiles,
  type FetchTile,
  type TileContent,
} from '../lib/tileLocate';
import {BasemapAttribution, BasemapStyles, basemapTileLayer, switchBasemapView, type Georef} from './BasemapToggle';
import {IdentifyList} from './IdentifyList';
import {elementCssVar, selectedObjectFromRow, type SelectedObject} from './MapView';
import {MapTooltip} from './MapTooltip';

/** Số biểu tượng "Cần xem lại" vẽ tối đa (cùng giới hạn với MapView). */
const MAX_FLAG_MARKERS = 2000;

/** Nét theo linetype của layer (ô tile không mang linetype của từng object). */
function layerLinetype(layers: readonly LayerSummary[], key: string): string {
  const props = (layers.find(layer => layer.key === key)?.props ?? {}) as Record<string, unknown>;
  return typeof props.linetype === 'string' ? props.linetype : 'continuous';
}

/** Text hoặc MText trong một ô vector đã tải. */
interface TileText extends PointItem, TextContent {
  readonly layer: string;
  readonly kind: string;
  /** Màu riêng của object; không có thì theo label. */
  readonly ownColor: unknown;
}

function tileTextOf(feature: RenderFeature): TileText | null {
  const props = feature.getProperties() as Record<string, unknown>;
  const {oid, layer, kind} = props;
  if (typeof oid !== 'string' || typeof layer !== 'string' || typeof kind !== 'string' || !isTextType(kind)) return null;
  const [x, y] = feature.getFlatCoordinates();
  if (x === undefined || y === undefined) return null;
  return {oid, layer, kind, x, y, ownColor: props.color, ...textContentOf(props)};
}

/** Lớp ô ảnh và chỗ chuyển sang vector. */
interface ImagePlan {
  readonly layer: TileLayer<TileImage>;
  /** Từ độ phân giải này trở lên (nhìn xa) thì hiện ảnh. */
  readonly switchAt: number;
  /** Bộ tham số URL đang dùng (label, sáng/tối). */
  key: string;
  readonly urlOf: (layers: string | undefined, theme: 'light' | 'dark') => (coord: number[]) => string;
  readonly loads: ImageLoads;
  /** Id và hình của các ô ảnh thưa, để rê chuột và bấm chọn ngay trên ảnh. */
  readonly picks: PickTiles;
}

/** Con trỏ trên bản đồ: tọa độ của view và vị trí trong khung. */
interface Pointer {
  readonly coordinate: number[];
  readonly x: number;
  readonly y: number;
  readonly width: number;
  readonly height: number;
}

/** Các ô ảnh đang tải, để hủy khi đã phóng sang vector. */
interface ImageLoads {
  readonly running: Set<AbortController>;
  /** Đang xem vector: không tải ô ảnh nào nữa, giữ ảnh đã có. */
  stopped: boolean;
  /** Có ô bị hủy hoặc bị bỏ qua: khi về lại ảnh phải xin lại. */
  dropped: boolean;
  /** Số lần xin lại, để đổi khóa của nguồn ảnh. */
  round: number;
}

interface MapPlan {
  readonly image: ImagePlan | null;
  /** Lớp ảnh đang được dùng (không bị tùy chỉnh hiển thị thay bằng vector). */
  imagesOn: boolean;
}

const RING_PIXELS = 16;

/** Số object tối đa trong danh sách ở chỗ vừa bấm, bằng giới hạn của `/identify`. */
const MAX_PICKED = 10;

/** Vùng đệm quanh ô trong dữ liệu của máy chủ (điểm ảnh của ô): xa hơn thì không biết có object nào. */
const TILE_MARGIN_PIXELS = 8;

const VIEWING_LABELS = {
  image: 'repo.raster.viewingImage',
  imageLoading: 'repo.raster.viewingImageLoading',
  imageUntilVector: 'repo.raster.viewingImageUntilVector',
  vector: 'repo.raster.viewingVector',
  vectorLoading: 'repo.raster.viewingVectorLoading',
  vectorCustom: 'repo.raster.viewingVectorCustom',
} as const;

/** Chỉ báo phải nói đúng thứ đang thấy: ảnh phóng to vẫn là ảnh cho tới khi ô vector vẽ xong. */
function viewingLabel(
  viewing: 'raster' | 'vector',
  state: {readonly imagesOn: boolean; readonly untilVector: boolean; readonly loading: boolean},
): keyof typeof VIEWING_LABELS {
  if (viewing === 'raster') return state.loading ? 'imageLoading' : 'image';
  if (!state.imagesOn) return 'vectorCustom';
  if (state.untilVector) return 'imageUntilVector';
  return state.loading ? 'vectorLoading' : 'vector';
}

const PICK_NOTES = {
  identifying: 'repo.raster.identifying',
  tooMany: 'repo.raster.tooMany',
  failed: 'repo.raster.identifyFailed',
} as const;

/** Trên ảnh, object chỉ cỡ vài điểm ảnh thì tô sáng bằng một vòng quanh nó; `null` khi đủ lớn để tô thẳng. */
function ringAround(extent: Extent | undefined, map: OlMap): Feature<Geometry> | null {
  const resolution = map.getView().getResolution();
  if (extent === undefined || resolution === undefined || isEmpty(extent)) return null;
  if (Math.max(getWidth(extent), getHeight(extent)) >= RING_PIXELS * resolution) return null;
  return new Feature<Geometry>(circlePolygon(new Circle(getCenter(extent), (RING_PIXELS / 2) * resolution), 24));
}

/** Khung lấy hình đầy đủ quanh điểm bấm; rộng hơn dung sai của `/identify` một chút vì ở vĩ độ cao hai bên lệch nhau. */
function pickBox(coordinate: readonly number[], resolution: number): Extent {
  const [x = 0, y = 0] = coordinate;
  const pad = resolution * IDENTIFY_PIXELS * 1.25;
  return [x - pad, y - pad, x + pad, y + pad];
}

/** Các object ở chỗ vừa bấm, kèm chỗ đặt danh sách trong khung bản đồ. */
interface PickedList {
  readonly items: readonly SelectedObject[];
  readonly x: number;
  readonly y: number;
  readonly width: number;
  readonly height: number;
}

/**
 * Tải một ô ảnh. Tự gọi `fetch` để phân biệt ô trống (204) với ô lỗi, và để hủy
 * được: ô ảnh vẽ lần đầu mất vài giây, trình duyệt chỉ mở sáu kết nối tới máy
 * chủ, nên ô ảnh không còn cần sẽ bắt ô vector phải đợi.
 */
function loadImageTile(
  tile: ImageTile,
  url: string,
  {loads, picks}: Pick<ImagePlan, 'loads' | 'picks'>,
  onError: () => void,
): void {
  if (loads.stopped) {
    loads.dropped = true;
    // Trạng thái lỗi làm OpenLayers vẽ tiếp ô thô hơn đã có.
    tile.setState(TileState.ERROR);
    return;
  }
  const controller = new AbortController();
  loads.running.add(controller);
  fetch(url, {credentials: 'include', signal: controller.signal})
    .then(async response => {
      if (response.ok) picks.setCount(url, response.headers.get('Cadgit-Object-Count'));
      if (response.status === 204) {
        const blank = document.createElement('canvas');
        blank.width = 1;
        blank.height = 1;
        tile.setImage(blank);
        return;
      }
      if (!response.ok) throw new Error(String(response.status));
      const address = URL.createObjectURL(await response.blob());
      const image = tile.getImage() as HTMLImageElement;
      const release = () => {
        URL.revokeObjectURL(address);
      };
      image.addEventListener('load', release, {once: true});
      image.addEventListener('error', release, {once: true});
      image.src = address;
    })
    .catch(() => {
      tile.setState(TileState.ERROR);
      if (!controller.signal.aborted) onError();
    })
    .finally(() => {
      loads.running.delete(controller);
    });
}

/**
 * Bản đồ bằng ô do máy chủ dựng (vector và ảnh) cho bản vẽ vượt ngưỡng: cùng giao diện với
 * `MapView` nhưng hình lấy từng ô MVT từ máy chủ thay vì tải cả GeoJSON.
 *
 * - Bật/tắt layer, màu, độ đục, ẩn chữ, ẩn kiểu hình: trong hàm style (một
 *   lớp `VectorTileLayer`, độ đục trộn vào màu theo layer).
 * - `/map-info` cho biết commit, khung bao và mức chuyển lớp: nhìn xa hơn mức
 *   đó thì vẽ ô ảnh, từ mức đó thì vẽ ô vector. Tùy chỉnh hiển thị mà ảnh không
 *   vẽ được thì dùng vector ở mọi mức.
 * - Đang xem ảnh, ô có ít object: con trỏ dừng thì tải id và hình của ô một lần, rồi rê chuột và bấm
 *   được trả lời tại chỗ. Ô dày, ô chưa tải, màn hình cảm ứng: bấm thì hỏi `/identify`.
 * - Đang xem vector, rê chuột, bấm: dò hình đã vẽ trong ô; bấm thì hỏi thêm `/features` với
 *   `bbox` nhỏ quanh điểm bấm để panel có đủ thuộc tính và hình đầy đủ.
 * - "Cần xem lại", tô sáng: canvas phủ, hình lấy từ các ô đã tải ở mức zoom hiện tại.
 * - Khung toàn cảnh: `bbox` của `/map-info`; không lấy được thì ước lượng.
 * - Tới một object chưa có trong ô đã tải: xem effect "Zoom tới object".
 */
export function TileMapView({
  owner,
  repo,
  refName,
  layers,
  visible,
  selectedOid,
  hoveredOid,
  dark,
  onSelect,
  onHover,
  mapRef,
  fitSignal,
  focusOid,
  focusLayer,
  focusSignal,
  basemapOn,
  georef,
  flaggedOids,
  display,
}: {
  owner: string;
  repo: string;
  refName: string;
  layers: LayerSummary[];
  visible: ReadonlySet<string>;
  selectedOid: string | null;
  hoveredOid: string | null;
  dark: boolean;
  onSelect: (info: SelectedObject | null) => void;
  onHover: (info: SelectedObject | null) => void;
  mapRef: React.MutableRefObject<OlMap | null>;
  fitSignal?: number;
  focusOid?: string | null;
  /** Layer của object cần tới, nếu đã biết (không biết thì hỏi lịch sử object). */
  focusLayer?: string | null;
  focusSignal?: number;
  basemapOn?: boolean;
  georef?: Georef | null;
  flaggedOids?: ReadonlySet<string>;
  display?: DisplaySettings;
}) {
  const t = useT();
  const useBasemap = basemapOn === true && georef !== null && georef !== undefined;
  const mapInfoQuery = useMapInfo(owner, repo, refName, useBasemap, JSON.stringify(georef ?? null));
  const mapInfo = mapInfoQuery.data;
  const mapInfoReady = mapInfo !== undefined || mapInfoQuery.isError;
  const commit = mapInfo?.commit ?? null;
  const cacheKey = mapInfo?.cacheKey;
  const vectorMinZoom = mapInfo?.vectorMinZoom ?? null;
  const bbox = mapInfo?.bbox ?? null;
  const bboxKey = bbox?.join(',') ?? '';
  /** Nơi hỏi object: các hàm xử lý sự kiện chỉ được gắn một lần nên đọc qua ref. */
  const requestRef = useRef({owner, repo, ref: refName});
  requestRef.current = {owner, repo, ref: commit ?? refName};
  const containerRef = useRef<HTMLDivElement | null>(null);
  const highlightCanvasRef = useRef<HTMLCanvasElement | null>(null);
  const selectRef = useRef(onSelect);
  selectRef.current = onSelect;
  const hoverRef = useRef(onHover);
  hoverRef.current = onHover;
  const layersRef = useRef(layers);
  layersRef.current = layers;
  const selectedRef = useRef<string | null>(selectedOid);
  selectedRef.current = selectedOid;
  const hoveredRef = useRef<string | null>(hoveredOid);
  hoveredRef.current = hoveredOid;
  const darkRef = useRef(dark);
  darkRef.current = dark;
  const visibleRef = useRef(visible);
  visibleRef.current = visible;
  const displayRef = useRef<DisplaySettings>(display ?? EMPTY_DISPLAY);
  displayRef.current = display ?? EMPTY_DISPLAY;
  const flaggedRef = useRef<ReadonlySet<string> | undefined>(flaggedOids);
  flaggedRef.current = flaggedOids;
  const layerColorRef = useRef(new Map<string, string>());
  const hoverStrokeRef = useRef('#0969DA');
  const warnStrokeRef = useRef('#9A6700');
  const warnInkRef = useRef('#FFFFFF');
  const tileLayerRef = useRef<VectorTileLayer<FeatureLike> | null>(null);
  const sourceRef = useRef<VectorTileSource<FeatureLike> | null>(null);
  /** Hình trong các ô đã tải: mức z → oid → các mảnh (một object có thể nằm trên nhiều ô). */
  const partsRef = useRef(new Map<number, Map<string, RenderFeature[]>>());
  /** Hình của từng ô đã tải (khóa `z/x/y` của OpenLayers), theo thứ tự máy chủ trả: để dò hình dưới con trỏ. */
  const tileFeaturesRef = useRef(new Map<string, RenderFeature[]>());
  /** Chữ của từng ô đã tải, cùng khóa với `tileFeaturesRef`. */
  const tileTextsRef = useRef(new Map<string, TileText[]>());
  const textLayerRef = useRef<TextLayer | null>(null);
  const textColorsRef = useRef(new Map<string, string>());
  const georefRef = useRef(georef);
  georefRef.current = useBasemap ? georef : null;
  /** Hình đầy đủ của các object đã bấm hoặc đã tìm tới (lấy từ `/features`), theo oid. */
  const exactRef = useRef(new Map<string, Feature<Geometry>>());
  const extentRef = useRef<Extent | null>(null);
  /** Khung bản vẽ theo `/map-info`, `null` khi không lấy được (dùng khi tìm vị trí object trong layer lớn). */
  const extentReadyRef = useRef<Promise<Extent | null>>(Promise.resolve(null));
  const resolveExtentRef = useRef<(extent: Extent | null) => void>(() => {});
  const commitRef = useRef<string | null>(null);
  const needFitRef = useRef(true);
  const planRef = useRef<MapPlan | null>(null);
  const viewingRef = useRef<'raster' | 'vector'>('vector');
  /** Số thứ tự lần bấm trên ảnh: trả lời của lần bấm cũ thì bỏ. */
  const pickRef = useRef(0);
  const pickBoxRef = useRef<Extent | null>(null);
  /** Vị trí con trỏ gần nhất, `null` khi đã rời bản đồ: xét lại khi ô ảnh dưới con trỏ tải xong. */
  const pointerRef = useRef<Pointer | null>(null);
  /** Hình đang rê trên ảnh, chỉ phần nằm trong ô. */
  const imageHitRef = useRef<readonly RenderFeature[]>([]);
  const fetchTileRef = useRef<{grid: TileGrid; fetchTile: FetchTile} | null>(null);
  /** Bản đồ đã được đưa tới một object: khung toàn cảnh tới muộn không được ghi đè. */
  const focusedRef = useRef(false);
  const styleCacheRef = useRef(new Map<string, Style[]>());
  /** Chờ ô vector vẽ xong lần đầu sau khi chuyển từ ảnh. */
  const drawnRef = useRef<EventsKey | null>(null);
  const [tileErrors, setTileErrors] = useState(0);
  const [viewing, setViewing] = useState<'raster' | 'vector'>('vector');
  /** Đã sang vector nhưng màn hình còn ảnh phóng to. */
  const [untilVector, setUntilVector] = useState(false);
  const [imagesOn, setImagesOn] = useState(false);
  const [loading, setLoading] = useState(false);
  const [picked, setPicked] = useState<PickedList | null>(null);
  const [pickNote, setPickNote] = useState<'identifying' | 'tooMany' | 'failed' | null>(null);
  const [locate, setLocate] = useState<'locating' | 'failed' | null>(null);
  const [tooltip, setTooltip] = useState<{
    info: SelectedObject;
    x: number;
    y: number;
    width: number;
    height: number;
  } | null>(null);

  function refreshColors(): void {
    const getVar = elementCssVar(containerRef.current);
    hoverStrokeRef.current = getVar('--fgColor-accent') ?? (darkRef.current ? '#2F81F7' : '#0969DA');
    warnStrokeRef.current = getVar('--fgColor-attention') ?? (darkRef.current ? '#D29922' : '#9A6700');
    warnInkRef.current = getVar('--bgColor-default') ?? (darkRef.current ? '#0D1117' : '#FFFFFF');
    const colors = new Map<string, string>();
    for (const layer of layersRef.current) {
      colors.set(
        layer.key,
        effectiveLayerColor(
          {key: layer.key, props: (layer.props ?? {}) as {color?: unknown}},
          displayRef.current,
          {dark: darkRef.current, getVar},
        ),
      );
    }
    layerColorRef.current = colors;
    styleCacheRef.current.clear();
    textColorsRef.current.clear();
  }

  /** Áp label đang hiện, sáng/tối và tùy chỉnh hiển thị lên hai lớp. */
  function applyPresentation(): void {
    const plan = planRef.current;
    if (plan === null) return;
    const {image} = plan;
    const keys = visibleLayerKeys(layersRef.current, visibleRef.current);
    const presentation = rasterPresentation(displayRef.current, keys);
    plan.imagesOn = image !== null && presentation.usable;
    setImagesOn(plan.imagesOn);
    tileLayerRef.current?.setMaxResolution(image !== null && plan.imagesOn ? image.switchAt : Infinity);
    if (image !== null) {
      // `layers` rỗng nghĩa là mọi label (spec), nên tắt hết label thì ẩn cả lớp ảnh.
      image.layer.setVisible(plan.imagesOn && keys.length > 0);
      image.layer.setOpacity(presentation.opacity);
      const layersValue = layersParam(layersRef.current, keys);
      const theme = darkRef.current ? 'dark' : 'light';
      const key = JSON.stringify([theme, layersValue ?? null, image.loads.round]);
      if (key !== image.key) {
        image.key = key;
        image.layer.getSource()?.setTileUrlFunction(image.urlOf(layersValue, theme), key);
      }
    }
    updateViewing();
  }

  /** Thôi chờ ô vector: đã vẽ xong, hoặc không còn xem vector. */
  function endUntilVector(): void {
    if (drawnRef.current !== null) unByKey(drawnRef.current);
    drawnRef.current = null;
    setUntilVector(false);
    const image = planRef.current?.image;
    image?.layer.setMinResolution(image.switchAt);
  }

  /** Đang xem ảnh hay vector, theo độ phân giải của view. */
  function updateViewing(): void {
    const map = mapRef.current;
    const plan = planRef.current;
    if (map === null || plan === null) return;
    const {image} = plan;
    const resolution = map.getView().getResolution() ?? 0;
    const next = image !== null && plan.imagesOn && resolution >= image.switchAt ? 'raster' : 'vector';
    if (next === viewingRef.current) return;
    viewingRef.current = next;
    setViewing(next);
    hideHover();
    if (next === 'raster') {
      endUntilVector();
      if (image === null) return;
      image.loads.stopped = false;
      if (image.loads.dropped) {
        // Đổi khóa thì nguồn ảnh xin lại các ô đã bỏ; ô đã tải lấy từ cache của trình duyệt.
        image.loads.dropped = false;
        image.loads.round += 1;
        applyPresentation();
      }
      return;
    }
    clearPick();
    if (image === null) return;
    image.picks.cancel();
    image.loads.stopped = true;
    if (image.loads.running.size > 0) image.loads.dropped = true;
    for (const controller of image.loads.running) controller.abort();
    if (!plan.imagesOn) return;
    // Giữ ảnh bên dưới tới khi mọi ô vector vẽ xong, để bản đồ không trống lúc chuyển.
    image.layer.setMinResolution(0);
    setUntilVector(true);
    drawnRef.current = map.once('rendercomplete', endUntilVector) as EventsKey;
  }

  function clearPick(): void {
    pickRef.current += 1;
    setPicked(null);
    setPickNote(null);
  }

  function hideHover(): void {
    imageHitRef.current = [];
    setTooltip(null);
    if (hoveredRef.current !== null) hoverRef.current(null);
  }

  /** Đóng danh sách và trả tiêu điểm về bản đồ (lăn chuột để phóng chỉ chạy khi bản đồ có tiêu điểm). */
  function closeList(): void {
    clearPick();
    containerRef.current?.focus({preventScroll: true});
  }

  function styleFor(feature: FeatureLike): Style[] | undefined {
    const props = feature.getProperties() as Record<string, unknown>;
    const key = typeof props.layer === 'string' ? props.layer : '';
    if (!visibleRef.current.has(key)) return undefined;
    const kind = typeof props.kind === 'string' ? props.kind : '';
    // Chữ và dấu chấm của Text, MText do `TextLayer` vẽ.
    if (isTextType(kind) || !isFeatureShown(displayRef.current, key, kind)) return undefined;
    const type = feature instanceof RenderFeature ? feature.getType() : feature.getGeometry()?.getType();
    const polygon = type === 'Polygon' || type === 'MultiPolygon';
    const tileProps = {layer: key, color: props.color, linetype: props.linetype, lineweight: props.lineweight};
    const cacheKey = tileStyleKey(tileProps, polygon);
    const cached = styleCacheRef.current.get(cacheKey);
    if (cached !== undefined) return cached;
    const style = tileFeatureStyle({
      props: tileProps,
      polygon,
      layerColor: layerColorRef.current.get(key) ?? FALLBACK_STROKE,
      layerColorCustomized: displayRef.current.layers[key]?.color !== undefined,
      layerLinetype: layerLinetype(layersRef.current, key),
      display: displayRef.current,
      color: {dark: darkRef.current, getVar: elementCssVar(containerRef.current)},
      // Cùng thứ tự chồng với MapView (mỗi layer một VectorLayer theo thứ tự bảng layer).
      zIndex: Math.max(0, layersRef.current.findIndex(layer => layer.key === key)),
    });
    styleCacheRef.current.set(cacheKey, style);
    return style;
  }

  /** Màu chữ, cùng quy tắc với màu nét của object. */
  function textColor(text: TileText): string {
    const key = `${text.layer}|${typeof text.ownColor === 'string' ? text.ownColor : ''}`;
    let color = textColorsRef.current.get(key);
    if (color === undefined) {
      color = tileObjectColor({
        props: {layer: text.layer, color: text.ownColor},
        layerColor: layerColorRef.current.get(text.layer) ?? FALLBACK_STROKE,
        layerColorCustomized: displayRef.current.layers[text.layer]?.color !== undefined,
        color: {dark: darkRef.current, getVar: elementCssVar(containerRef.current)},
      });
      textColorsRef.current.set(key, color);
    }
    return color;
  }

  /** Các chữ cần vẽ trong khung nhìn; đang xem ảnh thì không có (ảnh đã có dấu chấm). */
  function* textsToDraw(map: OlMap, extent: Extent): Generator<TextItem> {
    const z = currentZ(map);
    const grid = sourceRef.current?.getTileGrid();
    if (viewingRef.current === 'raster' || z === null || grid === null || grid === undefined) return;
    for (const text of textsInTiles(tileTextsRef.current, grid, z, extent)) {
      if (!shown({layer: text.layer, kind: text.kind})) continue;
      yield {...text, color: textColor(text), opacity: layerOpacity(displayRef.current, text.layer)};
    }
  }

  /** Mức z của lưới nguồn ứng với độ phân giải đang xem. */
  function currentZ(map: OlMap): number | null {
    const source = sourceRef.current;
    const resolution = map.getView().getResolution();
    if (source === null || resolution === undefined) return null;
    const grid = source.getTileGrid();
    if (grid === null) return null;
    return Math.min(MAX_TILE_ZOOM, grid.getZForResolution(resolution, source.zDirection));
  }

  function partsOf(map: OlMap, oid: string): RenderFeature[] {
    const z = currentZ(map);
    if (z === null) return [];
    return partsRef.current.get(z)?.get(oid) ?? [];
  }

  function shown(props: Record<string, unknown>): boolean {
    const key = typeof props.layer === 'string' ? props.layer : '';
    if (!visibleRef.current.has(key)) return false;
    return isFeatureShown(displayRef.current, key, typeof props.kind === 'string' ? props.kind : '');
  }

  function isShown(feature: RenderFeature): boolean {
    return shown(feature.getProperties() as Record<string, unknown>);
  }

  function drawHighlights(): void {
    const map = mapRef.current;
    if (map === null) return;
    const specs: HighlightSpec[] = [];
    const pushParts = (oid: string | null, stroke: string, width: number, extra: Partial<HighlightSpec> = {}) => {
      if (oid === null) return 0;
      const exact = extra.marker === true ? undefined : exactRef.current.get(oid);
      if (exact !== undefined) {
        const props = exact.getProperties() as Record<string, unknown>;
        if (!shown({layer: props.layer, kind: props.type})) return 0;
        const ring = viewingRef.current === 'raster' ? ringAround(exact.getGeometry()?.getExtent(), map) : null;
        specs.push({feature: ring ?? exact, stroke, width, closed: ring !== null || props.closed === true, ...extra});
        return 1;
      }
      const parts = partsOf(map, oid);
      const first = parts[0];
      if (first === undefined || !shown(first.getProperties() as Record<string, unknown>)) return 0;
      for (const [index, part] of parts.entries()) {
        const feature = toFeature(part) as Feature<Geometry>;
        specs.push({
          feature,
          stroke,
          width,
          closed: part.getType() === 'Polygon',
          ...extra,
          marker: extra.marker === true && index === 0,
        });
      }
      return 1;
    };
    const flagged = flaggedRef.current;
    if (flagged !== undefined) {
      let drawn = 0;
      for (const oid of flagged) {
        if (drawn >= MAX_FLAG_MARKERS) break;
        drawn += pushParts(oid, warnStrokeRef.current, 3, {dash: [8, 5], marker: true, markerInk: warnInkRef.current});
      }
    }
    pushParts(selectedRef.current, hoverStrokeRef.current, 5);
    if (hoveredRef.current !== selectedRef.current) {
      const hits = viewingRef.current === 'raster' ? imageHitRef.current : [];
      const [first] = hits;
      if (first !== undefined && first.get('oid') === hoveredRef.current && !exactRef.current.has(first.get('oid') as string)) {
        if (isShown(first)) {
          const extent = createEmpty();
          for (const part of hits) extendExtent(extent, part.getExtent());
          const ring = ringAround(extent, map);
          const look = {stroke: hoverStrokeRef.current, width: 4};
          if (ring !== null) specs.push({feature: ring, ...look, closed: true});
          else {
            for (const part of hits) {
              specs.push({feature: toFeature(part) as Feature<Geometry>, ...look, closed: part.getType() === 'Polygon'});
            }
          }
        }
      } else pushParts(hoveredRef.current, hoverStrokeRef.current, 4);
    }
    paintHighlights(highlightCanvasRef.current, map, specs);
  }

  /** Object dưới con trỏ khi đang xem vector: nét gần nhất trước, rồi mặt chữ, rồi vùng nhỏ nhất. */
  function hitAt(map: OlMap, coordinate: number[]): RenderFeature | null {
    const z = currentZ(map);
    const grid = sourceRef.current?.getTileGrid();
    if (z === null || grid === null || grid === undefined) return null;
    const features = tileFeaturesRef.current.get(grid.getTileCoordForCoordAndZ(coordinate, z).join('/'));
    if (features === undefined) return null;
    const tolerance = (map.getView().getResolution() ?? 0) * TILE_PICK_PIXELS;
    const hit = pickInTile(features, coordinate, tolerance, isShown);
    if (hit !== null && isOnStroke(hit, coordinate, tolerance)) return hit;
    const pixel = map.getPixelFromCoordinate(coordinate) as number[] | null;
    const label = pixel === null ? null : (textLayerRef.current?.oidAt(pixel) ?? null);
    return (label === null ? undefined : partsOf(map, label)[0]) ?? hit;
  }

  /** Ô ảnh chứa `coordinate`: URL và vị trí trên lưới; `null` khi ảnh thu quá nhỏ để dò trong một ô. */
  function imageTileAt(map: OlMap, coordinate: number[]): {url: string; coord: TileCoord} | null {
    const source = planRef.current?.image?.layer.getSource();
    const grid = source?.getTileGrid();
    const resolution = map.getView().getResolution();
    if (source === null || source === undefined || grid === null || grid === undefined || resolution === undefined) return null;
    const z = grid.getZForResolution(resolution, source.zDirection);
    if (resolution * TILE_PICK_PIXELS > grid.getResolution(z) * TILE_MARGIN_PIXELS) return null;
    const coord = grid.getTileCoordForCoordAndZ(coordinate, z) as [number, number, number];
    const url = source.getTileUrlFunction()(coord, 1, map.getView().getProjection());
    return url === undefined ? null : {url, coord};
  }

  /** Rê chuột trên ảnh: ô đã tải thì dò tại chỗ, ô thưa chưa tải thì tải khi con trỏ dừng. */
  function hoverOnImage(map: OlMap, pointer: Pointer): void {
    const picks = planRef.current?.image?.picks;
    if (picks === undefined) return;
    const tile = imageTileAt(map, pointer.coordinate);
    const features = tile === null ? undefined : picks.featuresOf(tile.url);
    if (features === undefined) {
      hideHover();
      if (tile === null || !picks.isLoadable(tile.url)) {
        picks.skip();
        return;
      }
      picks.rest(tile.url, tile.coord, () => {
        const latest = pointerRef.current;
        if (latest !== null && viewingRef.current === 'raster') hoverOnImage(map, latest);
      });
      return;
    }
    picks.skip();
    const tolerance = (map.getView().getResolution() ?? 0) * TILE_PICK_PIXELS;
    const hit = pickInTile(features, pointer.coordinate, tolerance, isShown);
    const info = hit === null ? null : infoOf(hit);
    if (info === null) {
      hideHover();
      return;
    }
    const {x, y, width, height} = pointer;
    setTooltip({info, x, y, width, height});
    // Khối chèn có nhiều hình cùng oid: tô sáng tất cả, không chỉ hình dưới con trỏ.
    const parts = features.filter(feature => feature.get('oid') === info.oid);
    const moved = imageHitRef.current[0] !== parts[0];
    imageHitRef.current = parts;
    if (hoveredRef.current !== info.oid) hoverRef.current(info);
    // Cùng object nhưng sang ô khác: vẽ lại phần nằm trong ô mới.
    else if (moved) drawHighlights();
  }

  function infoOf(feature: RenderFeature): SelectedObject | null {
    return infoOfProps({oid: feature.get('oid'), layer: feature.get('layer'), type: feature.get('kind')});
  }

  function infoOfProps(props: Record<string, unknown>): SelectedObject | null {
    const row = objectRowFromProperties(props, layersRef.current);
    if (row === null) return null;
    return selectedObjectFromRow(row, layersRef.current, darkRef.current, elementCssVar(containerRef.current));
  }

  /** Ghi hình đầy đủ của một object (giữ tối đa vài chục object gần nhất). */
  function rememberExact(oid: string, feature: Feature<Geometry>): void {
    const exact = exactRef.current;
    exact.delete(oid);
    exact.set(oid, feature);
    while (exact.size > 32) {
      const oldest = exact.keys().next().value;
      if (oldest === undefined) break;
      exact.delete(oldest);
    }
  }

  /**
   * Hình đầy đủ của `oid` qua `/features` của riêng layer (có thể kèm `bbox`
   * theo hệ của view). `null` khi không có object đó trong kết quả.
   */
  async function exactFeature(
    oid: string,
    layer: string,
    box: Extent | null,
  ): Promise<{feature: Feature<Geometry>; props: Record<string, unknown>} | null> {
    const map = mapRef.current;
    if (map === null) return null;
    const {owner, repo, ref} = requestRef.current;
    const basemap = map.getView().getProjection().getCode() === 'EPSG:3857';
    const bbox = box === null ? undefined : (basemap ? transformExtent(box, 'EPSG:3857', 'EPSG:4326') : box).join(',');
    const collection = await api<FeatureCollection>(
      `/repos/${encodeURIComponent(owner)}/${encodeURIComponent(repo)}/features`,
      {query: {ref, layers: layer, bbox, crs: basemap ? 'EPSG:4326' : undefined}},
    );
    const found = collection.features.find(item => item.properties.oid === oid);
    if (found === undefined) return null;
    const feature = new GeoJSON().readFeature(found, {
      dataProjection: basemap ? 'EPSG:4326' : MODEL_PROJECTION,
      featureProjection: basemap ? 'EPSG:3857' : MODEL_PROJECTION,
    }) as Feature<Geometry>;
    return {feature, props: found.properties as unknown as Record<string, unknown>};
  }

  /** Chọn object và lấy hình đầy đủ của riêng nó để tô sáng (đang xem ảnh). */
  function selectWithExact(info: SelectedObject, box: Extent): void {
    selectRef.current(info);
    exactFeature(info.oid, info.layerKey, box)
      .then(found => {
        if (found === null || selectedRef.current !== info.oid) return;
        rememberExact(info.oid, found.feature);
        const full = infoOfProps(found.props);
        if (full !== null) selectRef.current(full);
        drawHighlights();
      })
      .catch(() => {
        // Panel vẫn có oid, layer, kiểu từ `/identify`; chỉ thiếu phần tô sáng và màu riêng.
      });
  }

  /** Chọn object gần nhất ở chỗ vừa bấm trên ảnh; nhiều object thì mở danh sách. */
  function showPicked(map: OlMap, items: readonly SelectedObject[], coordinate: number[], resolution: number): void {
    const nearest = items[0];
    if (nearest === undefined) {
      selectRef.current(null);
      return;
    }
    selectWithExact(nearest, pickBox(coordinate, resolution));
    const container = containerRef.current;
    if (items.length === 1 || container === null) return;
    pickBoxRef.current = pickBox(coordinate, resolution);
    const [x = 0, y = 0] = map.getPixelFromCoordinate(coordinate) ?? [];
    setPicked({items, x, y, width: container.clientWidth, height: container.clientHeight});
  }

  /** Object tại `coordinate` theo dữ liệu đã có của ô ảnh; `null` khi phải hỏi máy chủ. */
  function pickedInImageTile(map: OlMap, coordinate: number[], resolution: number): readonly SelectedObject[] | null {
    const picks = planRef.current?.image?.picks;
    const tile = imageTileAt(map, coordinate);
    if (picks === undefined || tile === null) return null;
    if (picks.countOf(tile.url) === 0) return [];
    const features = picks.featuresOf(tile.url);
    if (features === undefined) return null;
    const items = new Map<string, SelectedObject>();
    for (const feature of pickAllInTile(features, coordinate, resolution * TILE_PICK_PIXELS, isShown)) {
      const info = infoOf(feature);
      if (info !== null && !items.has(info.oid)) items.set(info.oid, info);
      if (items.size >= MAX_PICKED) break;
    }
    return items.size === 0 ? null : [...items.values()];
  }

  /** Bấm khi đang xem ảnh: tìm trong ô đã tải, không có thì hỏi máy chủ object nào ở đó. */
  function pickOnImage(map: OlMap, coordinate: number[]): void {
    clearPick();
    const pick = pickRef.current;
    const keys = visibleLayerKeys(layersRef.current, visibleRef.current);
    if (keys.length === 0) {
      selectRef.current(null);
      return;
    }
    const resolution = map.getView().getResolution() ?? 1;
    const local = pickedInImageTile(map, coordinate, resolution);
    if (local !== null) {
      showPicked(map, local, coordinate, resolution);
      return;
    }
    const crs: MapCrs = map.getView().getProjection().getCode() === 'EPSG:3857' ? 'EPSG:3857' : 'model';
    const {owner, repo, ref} = requestRef.current;
    setPickNote('identifying');
    api<IdentifyResult>(`/repos/${encodeURIComponent(owner)}/${encodeURIComponent(repo)}/identify`, {
      query: {ref, layers: layersParam(layersRef.current, keys), ...identifyQuery(coordinate, resolution, crs)},
    })
      .then(result => {
        if (pickRef.current !== pick) return;
        setPickNote(result.tooMany ? 'tooMany' : null);
        const items = result.objects
          .filter(object => isFeatureShown(displayRef.current, object.layer, object.kind))
          .map(object => infoOfProps({oid: object.oid, layer: object.layer, type: object.kind}))
          .filter((info): info is SelectedObject => info !== null);
        showPicked(map, items, coordinate, resolution);
      })
      .catch(() => {
        if (pickRef.current === pick) setPickNote('failed');
      });
  }

  // Dựng map một lần.
  useEffect(() => {
    const container = containerRef.current;
    if (container === null) return;
    const map = new OlMap({
      target: container,
      controls: defaultControls({attribution: false}),
      view: new View({projection: MODEL_PROJECTION, center: [0, 0], zoom: 2}),
    });
    mapRef.current = map;
    const textLayer = new TextLayer(
      extent => textsToDraw(map, extent),
      () => georefRef.current ?? null,
    );
    textLayer.setMap(map);
    textLayerRef.current = textLayer;
    map.set('cadgitTexts', textLayer);

    const onClick = (event: MapBrowserEvent<UIEvent>) => {
      if (viewingRef.current === 'raster') return;
      const hit = hitAt(map, event.coordinate);
      if (hit === null) {
        selectRef.current(null);
        return;
      }
      const info = infoOf(hit);
      selectRef.current(info);
      if (info === null) return;
      // Panel cần màu, linetype của object và hình đầy đủ: hỏi /features trong khung nhỏ quanh điểm bấm.
      const resolution = map.getView().getResolution() ?? 0;
      const pad = resolution * 6;
      // Bấm vào mặt chữ có thể ở xa điểm neo, còn `bbox` phải chạm điểm neo.
      const at = hit.getType() === 'Point' ? hit.getFlatCoordinates() : event.coordinate;
      const [x, y] = at as [number, number];
      const projection = map.getView().getProjection().getCode();
      const box: Extent =
        projection === 'EPSG:3857'
          ? transformExtent([x - pad, y - pad, x + pad, y + pad], 'EPSG:3857', 'EPSG:4326')
          : [x - pad, y - pad, x + pad, y + pad];
      const {owner, repo, ref} = requestRef.current;
      void api<FeatureCollection>(`/repos/${encodeURIComponent(owner)}/${encodeURIComponent(repo)}/features`, {
        query: {
          ref,
          layers: info.layerKey,
          bbox: box.join(','),
          crs: projection === 'EPSG:3857' ? 'EPSG:4326' : undefined,
        },
      })
        .then(collection => {
          if (selectedRef.current !== info.oid) return;
          const exact = collection.features.find(item => item.properties.oid === info.oid);
          if (exact === undefined) return;
          const feature = new GeoJSON().readFeature(exact, {
            dataProjection: projection === 'EPSG:3857' ? 'EPSG:4326' : MODEL_PROJECTION,
            featureProjection: projection === 'EPSG:3857' ? 'EPSG:3857' : MODEL_PROJECTION,
          }) as Feature<Geometry>;
          rememberExact(info.oid, feature);
          const row = objectRowFromProperties(exact.properties as unknown as Record<string, unknown>, layersRef.current);
          if (row !== null) {
            selectRef.current(
              selectedObjectFromRow(row, layersRef.current, darkRef.current, elementCssVar(containerRef.current)),
            );
          }
          drawHighlights();
        })
        .catch(() => {
          // Panel vẫn có oid, layer, kiểu từ ô tile; chỉ thiếu màu/linetype riêng của object.
        });
    };
    map.on('click', onClick);
    // Trên ảnh, mỗi lần bấm là một yêu cầu: đợi chắc không phải bấm đúp để phóng.
    const onSingleClick = (event: MapBrowserEvent<UIEvent>) => {
      if (viewingRef.current === 'raster') pickOnImage(map, event.coordinate);
    };
    map.on('singleclick', onSingleClick);

    const scheduleHover = createRafThrottle<Pointer>(pointer => {
      if (pointerRef.current === null) return;
      if (viewingRef.current === 'raster') {
        hoverOnImage(map, pointer);
        return;
      }
      const {coordinate, x, y, width, height} = pointer;
      const hit = hitAt(map, coordinate);
      const info = hit === null ? null : infoOf(hit);
      if (info === null) {
        hideHover();
        return;
      }
      setTooltip({info, x, y, width, height});
      if (hoveredRef.current !== info.oid) hoverRef.current(info);
    });
    const onPointerMove = (event: MapBrowserEvent<UIEvent>) => {
      if (event.dragging) return;
      const original = event.originalEvent as PointerEvent;
      // Ngón tay không rê: chạm vào ảnh thì hỏi `/identify`.
      if (viewingRef.current === 'raster' && original.pointerType === 'touch') return;
      const rect = container.getBoundingClientRect();
      const pointer: Pointer = {
        coordinate: event.coordinate,
        x: original.clientX - rect.left,
        y: original.clientY - rect.top,
        width: rect.width,
        height: rect.height,
      };
      pointerRef.current = pointer;
      scheduleHover(pointer);
    };
    map.on('pointermove', onPointerMove);
    map.on('postrender', drawHighlights);
    const onLoadStart = () => {
      setLoading(true);
    };
    const onLoadEnd = () => {
      setLoading(false);
    };
    map.on('loadstart', onLoadStart);
    map.on('loadend', onLoadEnd);
    const onMoveStart = () => {
      clearPick();
      planRef.current?.image?.picks.cancel();
    };
    map.on('movestart', onMoveStart);
    const resize = new ResizeObserver(() => {
      map.updateSize();
    });
    resize.observe(container);
    return () => {
      resize.disconnect();
      textLayer.setMap(null);
      textLayerRef.current = null;
      map.un('click', onClick);
      map.un('singleclick', onSingleClick);
      map.un('pointermove', onPointerMove);
      map.un('postrender', drawHighlights);
      map.un('loadstart', onLoadStart);
      map.un('loadend', onLoadEnd);
      map.un('movestart', onMoveStart);
      map.setTarget(undefined);
      mapRef.current = null;
    };
    // Dựng một lần; mọi thứ đổi theo ref đọc qua `requestRef` và các ref khác.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mapRef]);

  // Hệ của view và lớp nền theo ref: làm ngay, không đợi `/map-info`, vì phần
  // "Zoom tới object" bên dưới đọc hệ của view.
  useEffect(() => {
    const map = mapRef.current;
    if (map === null) return;
    switchBasemapView(map, useBasemap);
    exactRef.current = new Map();
    extentRef.current = null;
    commitRef.current = null;
    fetchTileRef.current = null;
    focusedRef.current = false;
    needFitRef.current = true;
    extentReadyRef.current = new Promise(resolve => {
      resolveExtentRef.current = resolve;
    });
    setLocate(null);
    if (!useBasemap) return;
    const basemap = basemapTileLayer();
    map.getLayers().insertAt(0, basemap);
    return () => {
      map.removeLayer(basemap);
    };
  }, [mapRef, owner, repo, refName, useBasemap]);

  // Lớp ảnh và lớp vector của commit mà `/map-info` trả về, rồi co khung toàn cảnh.
  useEffect(() => {
    const map = mapRef.current;
    if (map === null || !mapInfoReady) return;
    partsRef.current = new Map();
    tileFeaturesRef.current = new Map();
    tileTextsRef.current = new Map();
    if (commitRef.current !== null && commitRef.current !== commit) exactRef.current = new Map();
    commitRef.current = commit;
    setTileErrors(0);
    clearPick();
    refreshColors();

    const format = new MVT({layerName: 'mvt:layer'});
    const crs: MapCrs = useBasemap ? 'EPSG:3857' : 'model';
    const projection = useBasemap ? 'EPSG:3857' : MODEL_PROJECTION;
    const gridUpTo = (maxZoom: number) =>
      useBasemap ? createXYZ({maxZoom, tileSize: TILE_PIXELS}) : modelTileGrid(maxZoom);
    const grid = gridUpTo(MAX_TILE_ZOOM);
    const parts = partsRef.current;
    const tileFeatures = tileFeaturesRef.current;
    const tileTexts = tileTextsRef.current;
    const urlOptions: TileUrlOptions = {ref: commit ?? refName, crs, k: cacheKey};
    const drawing = bbox === null ? null : useBasemap ? transformExtent(bbox, 'EPSG:4326', 'EPSG:3857') : [...bbox];
    const source = new VectorTileSource<FeatureLike>({
      projection: useBasemap ? 'EPSG:3857' : MODEL_PROJECTION,
      tileGrid: grid,
      format,
      tileUrlFunction: coord => {
        const [z, x, olY] = coord as [number, number, number];
        return tileUrl(owner, repo, {z, x, y: useBasemap ? olY : modelTileY(olY)}, urlOptions);
      },
      tileLoadFunction: (tile, url) => {
        const vectorTile = tile as VectorTile;
        vectorTile.setLoader((extent, _resolution, projection) => {
          fetch(url, {credentials: 'include'})
            .then(async response => {
              if (response.status === 204) {
                tileTexts.set(vectorTile.getTileCoord().join('/'), []);
                vectorTile.setFeatures([]);
                return;
              }
              if (!response.ok) throw new Error(String(response.status));
              const buffer = await response.arrayBuffer();
              const features = format.readFeatures(buffer, {extent, featureProjection: projection});
              const z = vectorTile.getTileCoord()[0] ?? 0;
              let byOid = parts.get(z);
              if (byOid === undefined) {
                byOid = new Map();
                parts.set(z, byOid);
              }
              for (const feature of features) {
                const oid = feature.get('oid');
                if (typeof oid !== 'string' || !(feature instanceof RenderFeature)) continue;
                const list = byOid.get(oid);
                if (list === undefined) byOid.set(oid, [feature]);
                else list.push(feature);
              }
              const drawn = features.filter(
                (feature): feature is RenderFeature =>
                  feature instanceof RenderFeature && typeof feature.get('oid') === 'string',
              );
              const tileKey = vectorTile.getTileCoord().join('/');
              tileFeatures.set(tileKey, drawn);
              tileTexts.set(
                tileKey,
                drawn.map(tileTextOf).filter((text): text is TileText => text !== null),
              );
              vectorTile.setFeatures(features);
            })
            .catch(() => {
              vectorTile.setState(TileState.ERROR);
              setTileErrors(count => count + 1);
            });
        });
      },
    });
    sourceRef.current = source;
    const tileLayer = new VectorTileLayer<FeatureLike>({
      source,
      style: feature => styleFor(feature),
      renderMode: 'hybrid',
      declutter: false,
      zIndex: 2,
    });
    tileLayerRef.current = tileLayer;
    map.addLayer(tileLayer);

    const switchAt = switchResolution(grid, vectorMinZoom);
    let image: ImagePlan | null = null;
    if (switchAt !== null && vectorMinZoom !== null) {
      const loads: ImageLoads = {running: new Set(), stopped: false, dropped: false, round: 0};
      const picks = new PickTiles(async (imageUrl, coord, signal) => {
        const response = await fetch(pickTileUrl(imageUrl), {credentials: 'include', signal});
        if (response.status === 204) return [];
        if (!response.ok) throw new Error(String(response.status));
        const body = await readUpTo(response, PICK_TILE_BYTES);
        if (body === null) return null;
        const read = format.readFeatures(body, {
          extent: grid.getTileCoordExtent([...coord]),
          featureProjection: projection,
        });
        return read.filter(
          (feature): feature is RenderFeature => feature instanceof RenderFeature && typeof feature.get('oid') === 'string',
        );
      });
      const imageSource = new TileImage({
        projection,
        // Không có ô ảnh mịn hơn mức chuyển: lúc đợi ô vector thì phóng to ô đã có.
        tileGrid: gridUpTo(vectorMinZoom),
        tileLoadFunction: (tile, url) => {
          loadImageTile(tile as ImageTile, url, {loads, picks}, () => {
            setTileErrors(count => count + 1);
          });
        },
      });
      const layer = new TileLayer({
        source: imageSource,
        // Ngoài khung bản vẽ chỉ có ô trống: không xin. Nới 2% để nét ở mép không bị cắt.
        extent:
          drawing === null
            ? undefined
            : bufferExtent(drawing, Math.max(getWidth(drawing), getHeight(drawing), 1) * 0.02),
        minResolution: switchAt,
        zIndex: 1,
      });
      map.addLayer(layer);
      image = {
        layer,
        switchAt,
        key: '',
        urlOf: (layersValue, theme) => coord => {
          const [z, x, olY] = coord as [number, number, number];
          return rasterUrl(
            owner,
            repo,
            {z, x, y: useBasemap ? olY : modelTileY(olY)},
            {...urlOptions, layers: layersValue, theme},
          );
        },
        loads,
        picks,
      };
    }
    planRef.current = {image, imagesOn: false};
    applyPresentation();
    const view = map.getView();
    view.on('change:resolution', updateViewing);

    // Ô tải riêng (ngoài lớp vẽ) để dò khung bản vẽ và vị trí object: giải mã MVT
    // thành khung từng object theo hệ của view.
    const viewProjection = getProjection(useBasemap ? 'EPSG:3857' : MODEL_PROJECTION);
    const fetchTile: FetchTile = async (coord, layer) => {
      const [z, x, olY] = coord;
      const url = tileUrl(owner, repo, {z, x, y: useBasemap ? olY : modelTileY(olY)}, {...urlOptions, layers: layer});
      const response = await fetch(url, {credentials: 'include'});
      if (response.status === 204) return null;
      if (!response.ok) throw new Error(String(response.status));
      const buffer = await response.arrayBuffer();
      const read = format.readFeatures(buffer, {
        extent: grid.getTileCoordExtent(coord),
        featureProjection: viewProjection ?? undefined,
      });
      const content: TileContent = {extent: createEmpty(), objects: new Map<string, Extent>()};
      const objects = content.objects as Map<string, Extent>;
      for (const feature of read) {
        if (!(feature instanceof RenderFeature)) continue;
        const featureExtent = feature.getExtent();
        extendExtent(content.extent, featureExtent);
        const oid = feature.get('oid');
        if (typeof oid !== 'string') continue;
        const known = objects.get(oid);
        if (known === undefined) objects.set(oid, [...featureExtent]);
        else extendExtent(known, featureExtent);
      }
      return content;
    };
    fetchTileRef.current = {grid, fetchTile};

    const fit = (extent: Extent) => {
      // Đã phóng tới một object (ví dụ liên kết ?oid=) thì không co về toàn cảnh nữa.
      if (focusedRef.current) return;
      const target = fitTargetOf({minX: extent[0] ?? 0, minY: extent[1] ?? 0, maxX: extent[2] ?? 0, maxY: extent[3] ?? 0});
      view.fit(target.extent, {padding: [40, 40, 40, 40], maxZoom: target.maxZoom});
    };
    // Nhánh vừa có commit mới thì giữ nguyên chỗ người dùng đang xem.
    if (commit !== null) {
      const needFit = needFitRef.current;
      needFitRef.current = false;
      extentRef.current = drawing;
      extentReadyRef.current = Promise.resolve(drawing);
      if (needFit && drawing !== null) fit(drawing);
      resolveExtentRef.current(drawing);
    } else {
      // Không có `/map-info` thì không biết khung bản vẽ; người dùng thử lại bằng nút dưới bản đồ.
      resolveExtentRef.current(null);
    }
    return () => {
      view.un('change:resolution', updateViewing);
      endUntilVector();
      map.removeLayer(tileLayer);
      if (image !== null) {
        map.removeLayer(image.layer);
        image.loads.stopped = true;
        for (const controller of image.loads.running) controller.abort();
        image.picks.cancel();
      }
      imageHitRef.current = [];
      planRef.current = null;
    };
    // Đổi màu, layer hiện/ẩn không dựng lại nguồn tile (effect dưới).
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mapRef, owner, repo, refName, useBasemap, mapInfoReady, commit, cacheKey, vectorMinZoom, bboxKey]);

  // Bật/tắt layer, đổi sáng/tối, đổi tùy chỉnh hiển thị: chỉ vẽ lại style.
  useEffect(() => {
    refreshColors();
    applyPresentation();
    tileLayerRef.current?.changed();
    drawHighlights();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [visible, dark, display, layers]);

  useEffect(() => {
    drawHighlights();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selectedOid, hoveredOid, flaggedOids]);

  useEffect(() => {
    if (fitSignal === undefined) return;
    const map = mapRef.current;
    const extent = extentRef.current;
    if (map === null || extent === null) return;
    const target = fitTargetOf({minX: extent[0] ?? 0, minY: extent[1] ?? 0, maxX: extent[2] ?? 0, maxY: extent[3] ?? 0});
    map.getView().fit(target.extent, {padding: [40, 40, 40, 40], maxZoom: target.maxZoom});
  }, [mapRef, fitSignal]);

  // Zoom tới object (danh sách, ô tìm, liên kết ?oid=, bảng "Cần xem lại"), kể cả
  // object chưa nằm trong ô đã tải:
  // 1. có trong ô đã tải: phóng tới đó ngay;
  // 2. layer không quá LAYER_LOAD_BUDGET object: lấy hình đúng qua `/features` của layer;
  // 3. layer lớn: dò ô tile chỉ của layer đó để biết chỗ, rồi lấy hình đúng qua `bbox` nhỏ.
  useEffect(() => {
    if (focusOid === undefined || focusOid === null) return;
    const map = mapRef.current;
    if (map === null) return;
    const oid = focusOid;
    const reduced = typeof window !== 'undefined' && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    const fitTo = (extent: Extent) => {
      focusedRef.current = true;
      map.getView().fit(extent, {padding: [80, 80, 80, 80], maxZoom: 28, duration: reduced ? 0 : 250});
    };
    let cancelled = false;
    const loaded = createEmpty();
    for (const byOid of partsRef.current.values()) {
      for (const part of byOid.get(oid) ?? []) extendExtent(loaded, part.getExtent());
    }
    const known = exactRef.current.get(oid)?.getGeometry()?.getExtent();
    if (known !== undefined && !isEmpty(known)) {
      setLocate(null);
      fitTo(known);
      return;
    }
    if (!isEmpty(loaded)) {
      setLocate(null);
      fitTo(loaded);
      const layer = focusLayer ?? null;
      if (planRef.current?.imagesOn !== true || layer === null) return;
      // Object lớn thì khung vừa phóng có thể vẫn là ảnh, không có hình để tô sáng: lấy hình đầy đủ.
      exactFeature(oid, layer, loaded)
        .then(found => {
          if (found === null || cancelled) return;
          rememberExact(oid, found.feature);
          drawHighlights();
        })
        .catch(() => {
          // Bản đồ đã tới đúng chỗ; chỉ thiếu phần tô sáng.
        });
      return () => {
        cancelled = true;
      };
    }
    setLocate('locating');
    const run = async (): Promise<boolean> => {
      const layer = focusLayer ?? (await fetchObjectState(owner, repo, refName, oid))?.layer ?? null;
      if (layer === null || cancelled) return false;
      const count = layersRef.current.find(entry => entry.key === layer)?.objectCount ?? Number.POSITIVE_INFINITY;
      let found: {feature: Feature<Geometry>; props: Record<string, unknown>} | null = null;
      let approx: Extent | null = null;
      if (count <= LAYER_LOAD_BUDGET) {
        found = await exactFeature(oid, layer, null);
      } else {
        const drawing = await extentReadyRef.current;
        const probe = fetchTileRef.current;
        if (probe === null || drawing === null || cancelled) return false;
        approx = await locateInTiles(probe.grid, drawing, oid, layer, probe.fetchTile);
        if (approx === null || cancelled) return false;
        const [minX = 0, minY = 0, maxX = 0, maxY = 0] = approx;
        const pad = Math.max(maxX - minX, maxY - minY) * 0.05;
        found = await exactFeature(oid, layer, bufferExtent(approx, pad));
      }
      if (cancelled) return false;
      const extent = found?.feature.getGeometry()?.getExtent() ?? approx;
      if (extent === null || extent === undefined || isEmpty(extent)) return false;
      if (found !== null) {
        rememberExact(oid, found.feature);
        if (selectedRef.current === oid) {
          const row = objectRowFromProperties(found.props, layersRef.current);
          if (row !== null) {
            selectRef.current(selectedObjectFromRow(row, layersRef.current, darkRef.current, elementCssVar(containerRef.current)));
          }
        }
      }
      fitTo(extent);
      drawHighlights();
      return true;
    };
    run()
      .then(ok => {
        if (!cancelled) setLocate(ok ? null : 'failed');
      })
      .catch(() => {
        if (!cancelled) setLocate('failed');
      });
    return () => {
      cancelled = true;
    };
    // focusLayer đi kèm focusOid; đổi riêng nó không cần tìm lại.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mapRef, focusOid, focusSignal]);

  return (
    <Box>
      <BasemapStyles />
      <Box sx={{position: 'relative'}}>
        <Box
          ref={containerRef}
          tabIndex={0}
          onKeyDown={(event: React.KeyboardEvent) => {
            if (event.key !== 'Escape') return;
            clearPick();
            onSelect(null);
          }}
          onPointerLeave={() => {
            pointerRef.current = null;
            planRef.current?.image?.picks.cancel();
            hideHover();
          }}
          role="application"
          aria-label={t('repo.map.label')}
          data-map-mode="tiles"
          data-map-view={viewing}
          className={useBasemap && dark ? 'cadgit-map cadgit-map--dark' : 'cadgit-map'}
          sx={{
            width: '100%',
            height: ['320px', '420px', '520px'],
            border: 1,
            borderColor: 'border.default',
            borderRadius: 2,
            bg: 'canvas.subtle',
            overflow: 'hidden',
            cursor: 'grab',
            '&:focus-visible': {outline: '2px solid var(--fgColor-accent)', outlineOffset: '2px'},
          }}
        />
        <canvas
          ref={highlightCanvasRef}
          aria-hidden="true"
          className="cadgit-highlight"
          style={{position: 'absolute', top: 0, left: 0, pointerEvents: 'none', zIndex: 1}}
        />
        {tooltip !== null ? (
          <MapTooltip
            info={tooltip.info}
            x={tooltip.x}
            y={tooltip.y}
            containerWidth={tooltip.width}
            containerHeight={tooltip.height}
          />
        ) : null}
        {picked !== null ? (
          <IdentifyList
            items={picked.items}
            selectedOid={selectedOid}
            x={picked.x}
            y={picked.y}
            containerWidth={picked.width}
            containerHeight={picked.height}
            onPick={info => {
              closeList();
              if (pickBoxRef.current !== null) selectWithExact(info, pickBoxRef.current);
            }}
            onClose={closeList}
          />
        ) : null}
        {vectorMinZoom !== null ? (
          <Text
            role="status"
            sx={{
              position: 'absolute',
              right: 2,
              top: 2,
              zIndex: 2,
              pointerEvents: 'none',
              px: 2,
              py: 1,
              fontSize: 0,
              color: 'fg.default',
              bg: 'canvas.default',
              border: 1,
              borderColor: 'border.default',
              borderRadius: 2,
            }}
          >
            {t(VIEWING_LABELS[viewingLabel(viewing, {imagesOn, untilVector, loading})])}
          </Text>
        ) : null}
      </Box>
      {useBasemap ? <BasemapAttribution /> : null}
      {mapInfo === undefined ? (
        <Text
          role="status"
          sx={{color: mapInfoReady ? 'attention.fg' : 'fg.muted', fontSize: 1, mt: 1, display: 'block'}}
        >
          {mapInfoReady ? t('repo.tiles.infoFailed') : t('repo.tiles.infoLoading')}
          {mapInfoReady ? (
            <Button
              size="small"
              sx={{ml: 2}}
              onClick={() => {
                void mapInfoQuery.refetch();
              }}
            >
              {t('common.actions.retry')}
            </Button>
          ) : null}
        </Text>
      ) : null}
      {pickNote !== null ? (
        <Text
          role="status"
          sx={{color: pickNote === 'identifying' ? 'fg.muted' : 'attention.fg', fontSize: 1, mt: 1, display: 'block'}}
        >
          {t(PICK_NOTES[pickNote])}
        </Text>
      ) : null}
      {viewing === 'raster' && flaggedOids !== undefined && flaggedOids.size > 0 ? (
        <Text sx={{color: 'fg.muted', fontSize: 1, mt: 1, display: 'block'}}>{t('repo.raster.flagsHidden')}</Text>
      ) : null}
      {locate !== null ? (
        <Text role="status" sx={{color: locate === 'failed' ? 'attention.fg' : 'fg.muted', fontSize: 1, mt: 1, display: 'block'}}>
          {locate === 'failed' ? t('repo.tiles.locateFailed') : t('repo.tiles.locating')}
        </Text>
      ) : null}
      {tileErrors > 0 ? (
        <Text role="status" sx={{color: 'attention.fg', fontSize: 1, mt: 1, display: 'block'}}>
          {t('repo.tiles.loadError', {count: tileErrors})}
        </Text>
      ) : null}
      <Text sx={{color: 'fg.muted', fontSize: 1, mt: 1, display: 'block'}}>
        {t(vectorMinZoom !== null && viewing === 'raster' ? 'repo.raster.hint' : 'repo.map.hint')}
      </Text>
    </Box>
  );
}
