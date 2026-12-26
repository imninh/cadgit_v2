import type {FrameState} from 'ol/Map';
import {buffer, containsXY, type Extent} from 'ol/extent';
import Layer from 'ol/layer/Layer';
import type TileGrid from 'ol/tilegrid/TileGrid';
import {apply as applyTransform} from 'ol/transform';

import {POINT_RADIUS} from './featureStyle';
import {
  layoutTexts,
  textAt,
  type PlacedText,
  type TextItem,
  type TextLayout,
  type TextPlacement,
} from './textLayout';

/** Có đủ dấu tiếng Việt trên mọi hệ điều hành thường gặp. */
const FONT_FAMILY = 'Arial, "Liberation Sans", "Noto Sans", sans-serif';
/** Cỡ chữ dùng để đo và vẽ; phóng bằng ma trận nên không phải đổi `font` cho từng chữ. */
const FONT_SIZE = 100;
const FONT = `${FONT_SIZE}px ${FONT_FAMILY}`;
/** Tỉ lệ chiều cao chữ hoa trên cỡ chữ của Arial, khi trình duyệt không đo được. */
const CAP_RATIO = 0.716;
const MAX_MEASURED = 20_000;
/** Lấy cả chữ neo ngoài khung nhìn chừng này (điểm ảnh), vì chữ có thể kéo vào trong khung. */
const MARGIN = 512;

/** Lấy các chữ đang hiện trong `extent` (hệ của bản đồ). */
export type TextProvider = (extent: Extent, resolution: number) => Iterable<TextItem>;

/**
 * Lớp vẽ Text và MText, nằm trên mọi lớp hình.
 *
 * Không dùng `ol/style/Text`: lớp ô vector tính style theo độ phân giải của ô
 * chứ không theo mức phóng đang xem, nên chữ không co giãn đúng; và chữ bị bỏ
 * vì chồng nhau thì không để lại dấu chấm. Gắn bằng `setMap`, nên không nằm
 * trong `map.getLayers()` và không bị gỡ khi nạp lại dữ liệu.
 */
export class TextLayer extends Layer {
  private readonly canvas = document.createElement('canvas');
  private readonly widths = new Map<string, number>();
  private capRatio = 0;
  private layout: TextLayout = {labels: [], dots: []};

  constructor(
    /** Các chữ đang hiện, sau khi lọc label và tùy chỉnh hiển thị. */
    readonly provider: TextProvider,
    private readonly placement: () => TextPlacement,
  ) {
    super({zIndex: 3});
    this.canvas.className = 'cadgit-text-layer';
    this.canvas.style.position = 'absolute';
    this.canvas.style.left = '0';
    this.canvas.style.top = '0';
    this.canvas.style.width = '100%';
    this.canvas.style.height = '100%';
  }

  /** Oid của chữ đang vẽ tại một điểm ảnh của bản đồ; không tính dấu chấm. */
  oidAt(pixel: readonly number[]): string | null {
    return textAt(this.layout.labels, pixel)?.oid ?? null;
  }

  override render(frameState: FrameState | null): HTMLElement {
    if (frameState !== null) this.draw(frameState);
    return this.canvas;
  }

  private draw(frameState: FrameState): void {
    const [width = 0, height = 0] = frameState.size;
    const ratio = frameState.pixelRatio;
    const pixelWidth = Math.round(width * ratio);
    const pixelHeight = Math.round(height * ratio);
    if (this.canvas.width !== pixelWidth) this.canvas.width = pixelWidth;
    if (this.canvas.height !== pixelHeight) this.canvas.height = pixelHeight;
    const context = this.canvas.getContext('2d');
    if (context === null || frameState.extent === null) return;
    context.setTransform(ratio, 0, 0, ratio, 0, 0);
    context.clearRect(0, 0, width, height);
    context.font = FONT;
    context.textBaseline = 'alphabetic';

    const {resolution, rotation} = frameState.viewState;
    this.layout = layoutTexts(
      this.provider(buffer(frameState.extent, MARGIN * resolution), resolution),
      {
        width,
        height,
        resolution,
        rotation,
        toPixel: (x, y) => applyTransform(frameState.coordinateToPixelTransform, [x, y]) as [number, number],
      },
      this.placement(),
      line => this.widthOf(context, line),
    );
    // Chấm trước, chữ sau: chấm của chữ bị bỏ không che chữ được giữ.
    this.drawDots(context, width, height);
    for (const label of this.layout.labels) this.drawText(context, ratio, label);
    context.setTransform(1, 0, 0, 1, 0, 0);
    context.globalAlpha = 1;
  }

  private widthOf(context: CanvasRenderingContext2D, line: string): number {
    if (this.capRatio === 0) {
      const cap = context.measureText('H').actualBoundingBoxAscent;
      this.capRatio = cap > 0 ? cap / FONT_SIZE : CAP_RATIO;
    }
    let width = this.widths.get(line);
    if (width === undefined) {
      if (this.widths.size >= MAX_MEASURED) this.widths.clear();
      width = context.measureText(line).width / FONT_SIZE;
      this.widths.set(line, width);
    }
    return width / this.capRatio;
  }

  private drawDots(context: CanvasRenderingContext2D, width: number, height: number): void {
    // Mỗi màu một lần tô: bản vẽ lớn có hàng chục nghìn chấm.
    const groups = new Map<string, Array<{readonly x: number; readonly y: number; readonly item: TextItem}>>();
    for (const dot of this.layout.dots) {
      if (dot.x < -POINT_RADIUS || dot.y < -POINT_RADIUS || dot.x > width + POINT_RADIUS || dot.y > height + POINT_RADIUS) continue;
      const key = `${dot.item.color}|${dot.item.opacity}`;
      const list = groups.get(key);
      if (list === undefined) groups.set(key, [dot]);
      else list.push(dot);
    }
    for (const dots of groups.values()) {
      const first = dots[0];
      if (first === undefined) continue;
      context.fillStyle = first.item.color;
      context.globalAlpha = first.item.opacity;
      context.beginPath();
      for (const {x, y} of dots) {
        context.moveTo(x + POINT_RADIUS, y);
        context.arc(x, y, POINT_RADIUS, 0, Math.PI * 2);
      }
      context.fill();
    }
  }

  private drawText(context: CanvasRenderingContext2D, ratio: number, label: PlacedText): void {
    const zoom = label.size / (FONT_SIZE * this.capRatio);
    const a = ratio * label.cos * zoom;
    const b = ratio * label.sin * zoom;
    context.setTransform(a, b, -b, a, ratio * label.x, ratio * label.y);
    context.fillStyle = label.item.color;
    context.globalAlpha = label.item.opacity;
    context.textAlign = label.align;
    for (const [index, line] of label.lines.entries()) {
      context.fillText(line, 0, (label.firstBaseline + index * label.lineStep) / zoom);
    }
  }
}

/** Phần của `TextItem` đọc được từ thuộc tính của feature (`/features` hoặc ô MVT). */
export type TextContent = Pick<TextItem, 'text' | 'height' | 'rotation' | 'anchor'>;

export function textContentOf(props: Readonly<Record<string, unknown>>): TextContent {
  return {
    text: typeof props.text === 'string' ? props.text : '',
    height: typeof props.height === 'number' ? props.height : 0,
    rotation: typeof props.rotation === 'number' ? props.rotation : 0,
    anchor: typeof props.anchor === 'string' ? props.anchor : 'left-baseline',
  };
}

export interface PointItem {
  readonly oid: string;
  readonly x: number;
  readonly y: number;
}

/**
 * Chữ trong các ô vector đã tải, mỗi object một lần.
 *
 * Ô ở mức đang xem chưa tải xong thì lấy của ô thô hơn hoặc mịn hơn đã có, như
 * OpenLayers làm với nét, để chữ không nháy khi phóng.
 */
export function textsInTiles<T extends PointItem>(
  tiles: ReadonlyMap<string, readonly T[]>,
  grid: TileGrid,
  z: number,
  extent: Extent,
): T[] {
  const found = new Map<string, T>();
  const take = (items: readonly T[], within: Extent) => {
    for (const item of items) {
      if (containsXY(within, item.x, item.y)) found.set(item.oid, item);
    }
  };
  grid.forEachTileCoord(extent, z, coord => {
    const area = grid.getTileCoordExtent(coord);
    const own = tiles.get(coord.join('/'));
    if (own !== undefined) {
      take(own, area);
      return;
    }
    const center = [((area[0] ?? 0) + (area[2] ?? 0)) / 2, ((area[1] ?? 0) + (area[3] ?? 0)) / 2];
    for (let coarse = z - 1; coarse >= 0; coarse -= 1) {
      const items = tiles.get(grid.getTileCoordForCoordAndZ(center, coarse).join('/'));
      if (items === undefined) continue;
      take(items, area);
      return;
    }
    if (z >= grid.getMaxZoom()) return;
    grid.forEachTileCoord(area, z + 1, fine => {
      take(tiles.get(fine.join('/')) ?? [], area);
    });
  });
  return [...found.values()];
}
