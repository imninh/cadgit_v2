/**
 * Ô ảnh PNG của một ref — `GET …/raster/{z}/{x}/{y}`.
 *
 * PostGIS cắt và đơn giản hóa hình; luồng vẽ xuất PNG. Vẽ theo khối 4 × 4 ô (một
 * truy vấn cho 16 ô), lưu cache đĩa. Khóa của ảnh theo **nội dung ô**:
 * sau một commit chỉ ô chứa object đổi mới phải vẽ lại. Nội dung các ô của một
 * khối nằm trong một tệp danh sách nhỏ ở cùng cache, khóa theo mã băm cây; đó là
 * dữ liệu suy ra, thiếu hay hỏng thì dựng lại. Nơi gọi phải kiểm quyền trước khi
 * gọi `tile()` hay `thumbnail()`.
 */

import { createHash } from 'node:crypto';
import { setImmediate } from 'node:timers/promises';

import type { Pool } from 'pg';
import { z } from 'zod';

import {
  DARK_BACKGROUND,
  LIGHT_BACKGROUND,
  POLYGON_FILL_ALPHA,
  displayColor,
  ensureContrast,
  LAYER_FALLBACK_PALETTE,
  paletteIndex,
  hasOwnColor,
  linetypeToDash,
  lineweightToWidth,
  resolveLinetype,
  type LayerInfo,
} from '@cadgit/core';

import { bodyTailSql, parseBodyTail, type BodyTail } from '../blobTail.js';
import { georefCacheKey, type Georef } from '../georef.js';
import type { ResolvedRef } from '../resolveRef.js';
import { queryWithoutParallel } from '../serialQuery.js';
import { boxesOf, presentBoxes } from '../boxes.js';
import { snapshotOf, type RepoSnapshot } from '../snapshotCache.js';
import { TILE_LIST_VERSION, blockArea, blockCells, blockOf, cellDigest, cellMembers, objectBoxesOf } from '../tileIndex.js';
import {
  PIXEL_DIVISOR,
  SIMPLIFY_DIVISOR,
  candidatesInBounds,
  geometryInTileCrs,
  requireTileGeoref,
  type TileCandidate,
  type TileCrs,
  type TileRequest,
} from '../tiles.js';

import { DiskCache } from './diskCache.js';
import type { DrawGroup } from './drawWorker.js';
import { thumbnailFrame } from './frame.js';
import { DrawWorkerPool } from './workerPool.js';

export type RasterTheme = 'light' | 'dark';

export interface RasterRequest extends TileRequest {
  readonly theme: RasterTheme;
}

/** Tăng khi đổi cách vẽ (màu, nét, thư viện): ảnh cũ trong cache tự hết hiệu lực. */
export const RENDERER_VERSION = 3;

/** Tăng khi đổi cách chọn khung hay kiểu vẽ của ảnh thu nhỏ. */
const THUMBNAIL_VERSION = 2;
/** Đổi khi ảnh thu nhỏ của cùng một commit đổi; web gắn vào URL ảnh (`k`). */
export const THUMBNAIL_KEY = `${RENDERER_VERSION}.${THUMBNAIL_VERSION}`;

/** Cạnh ảnh (px), bằng ô vector mà web vẽ. */
export const RASTER_PIXELS = 512;
/** Số luồng vẽ; mỗi luồng giữ khoảng 16 MB cho một khối ảnh. */
const DRAW_WORKERS = 2;
/** Số khối làm cùng lúc (gồm cả truy vấn), để ô ảnh không chiếm hết pool kết nối DB. */
const MAX_ACTIVE_BLOCKS = 3;
/** Object rộng hơn chừng này ô mới bị cắt theo khối; cắt làm nét đứt lệch nhịp giữa hai khối. */
const CLIP_SPANS = 64;
/** Phần hình giữ lại ngoài mép khối khi cắt (tính theo cạnh ô), để viền cắt không lọt vào ảnh. */
const CLIP_MARGIN = 0.125;
/** Số object mỗi dòng kết quả, để không giá trị `bytea` nào quá lớn. */
const ROWS_PER_CHUNK = 50_000;

/** Ảnh của một ô (`null` khi không có gì để vẽ) và số object có hộp bao chạm ô. */
export interface RasterTile {
  readonly objectCount: number;
  readonly image: Uint8Array | null;
}

/** Nội dung của một ô: số object và mã băm của mọi thứ quyết định ảnh; ô trống có mã băm rỗng. */
const cellSchema = z.union([
  z.object({ count: z.literal(0), digest: z.literal('') }),
  z.object({ count: z.number().int().positive(), digest: z.string().regex(/^[0-9a-f]{64}$/) }),
]);
type CellEntry = z.output<typeof cellSchema>;

/** PNG của mọi ô trong khối, theo thứ tự của `blockCells`; `null` là ô trống. */
type Block = ReadonlyArray<Uint8Array | null>;

type Style = Omit<DrawGroup, 'data' | 'areas'>;

/** Kiểu vẽ của một object, từ layer và phần đuôi của blob. */
type StyleOf = (layerKey: string, layer: LayerInfo | undefined, tail: BodyTail) => Style;

/** Vùng cần vẽ, theo đơn vị của hệ ô. */
interface DrawArea {
  readonly crs: TileCrs;
  readonly georef: Georef | null;
  readonly styleOf: StyleOf;
  /** Bề rộng ứng với một ảnh `RASTER_PIXELS`. */
  readonly span: number;
  readonly bounds: readonly [minX: number, minY: number, maxX: number, maxY: number];
}

function sha256(parts: readonly unknown[]): string {
  return createHash('sha256').update(JSON.stringify(parts)).digest('hex');
}

/** Phần vị trí địa lý trong khóa cache; lưới mô hình không phụ thuộc vị trí. */
function placeKey(crs: TileCrs, georef: Georef | null): string {
  return crs === 'model' ? 'none' : georefCacheKey(georef);
}

/** Đọc tệp danh sách của một khối; `undefined` khi tệp hỏng. */
function parseCells(body: Buffer, length: number): readonly CellEntry[] | undefined {
  let value: unknown;
  try {
    value = JSON.parse(body.toString('utf8'));
  } catch {
    // Tệp hỏng: nơi gọi dựng lại rồi ghi đè.
    return undefined;
  }
  return z.array(cellSchema).length(length).safeParse(value).data;
}

export class RasterService {
  private readonly cache: DiskCache;
  private readonly workers = new DrawWorkerPool(DRAW_WORKERS);
  /** Khối đang vẽ: yêu cầu trùng chờ chung một lượt. */
  private readonly running = new Map<string, Promise<Block>>();
  /** Danh sách ô đang dựng, theo khóa của tệp danh sách. */
  private readonly runningCells = new Map<string, Promise<readonly CellEntry[]>>();
  private readonly runningThumbnails = new Map<string, Promise<Uint8Array | null>>();
  private active = 0;
  private readonly waiting: Array<() => void> = [];

  constructor(
    private readonly pool: Pool,
    options: { readonly cacheDir: string; readonly cacheMaxBytes: number },
  ) {
    this.cache = new DiskCache(options.cacheDir, options.cacheMaxBytes);
  }

  /** Ảnh và số object của một ô. */
  async tile(
    repoId: number,
    resolved: ResolvedRef,
    request: RasterRequest,
    georef: Georef | null,
  ): Promise<RasterTile> {
    requireTileGeoref(georef, request.crs);
    const listKey = this.listKey(repoId, resolved, request, georef);
    const cells = await this.cells(listKey, repoId, resolved, request, georef);
    const position = blockCells(request).findIndex((cell) => cell.x === request.x && cell.y === request.y);
    const { count, digest } = cells[position] as CellEntry;
    if (count === 0) return { objectCount: 0, image: null };
    const cached = await this.cache.get(this.imageKey(repoId, request, georef, request, digest));
    if (cached !== undefined) return { objectCount: count, image: cached.length === 0 ? null : cached };

    const blockKey = `${listKey}:${request.theme}`;
    let run = this.running.get(blockKey);
    if (run === undefined) {
      run = this.limited(() => this.block(repoId, resolved, request, georef, cells)).finally(() => {
        this.running.delete(blockKey);
      });
      this.running.set(blockKey, run);
    }
    return { objectCount: count, image: (await run)[position] ?? null };
  }

  /** PNG vuông của phần đông object trong bản vẽ, `null` khi không object nào có hình. */
  async thumbnail(repoId: number, resolved: ResolvedRef, theme: RasterTheme): Promise<Uint8Array | null> {
    const key = sha256(['thumbnail', THUMBNAIL_KEY, repoId, resolved.tree, theme]);
    const cached = await this.cache.get(key);
    if (cached !== undefined) return cached.length === 0 ? null : cached;

    let run = this.runningThumbnails.get(key);
    if (run === undefined) {
      run = this.limited(async () => {
        const image = await this.drawThumbnail(repoId, resolved, theme);
        await this.cache.set(key, image ?? new Uint8Array(0));
        return image;
      }).finally(() => {
        this.runningThumbnails.delete(key);
      });
      this.runningThumbnails.set(key, run);
    }
    return run;
  }

  private async drawThumbnail(repoId: number, resolved: ResolvedRef, theme: RasterTheme): Promise<Uint8Array | null> {
    const snapshot = await snapshotOf(this.pool, repoId, resolved.tree);
    const boxes = await boxesOf(this.pool, repoId, Object.values(snapshot.objects).map((object) => object.blob));
    const frame = thumbnailFrame(presentBoxes(boxes));
    if (frame === null) return null;
    const { left, top, span } = frame;
    const bounds = [left, top - span, left + span, top] as const;
    const candidates = await candidatesInBounds(this.pool, repoId, snapshot, bounds);
    const colors = categoryColors(new Set(candidates.map((candidate) => candidate.layer)), snapshot.layers);
    const groups = await this.groups(repoId, snapshot, candidates, {
      crs: 'model',
      georef: null,
      styleOf: (key, layer, tail) =>
        thumbnailStyle(key, layer, tail, theme, colors.get(key) ?? categoryColor(key), candidates.length),
      span,
      bounds,
    });
    const [image] = await this.workers.draw({
      tilePixels: RASTER_PIXELS,
      blockTiles: 1,
      left,
      top,
      pixelsPerUnit: RASTER_PIXELS / span,
      groups,
    });
    return image ?? null;
  }

  /** Khóa tệp danh sách của khối chứa ô. Không có `theme`: sáng và tối cùng nội dung. */
  private listKey(repoId: number, resolved: ResolvedRef, request: RasterRequest, georef: Georef | null): string {
    const block = blockOf(request);
    return sha256([
      'tile-list',
      TILE_LIST_VERSION,
      repoId,
      resolved.tree,
      request.crs,
      placeKey(request.crs, georef),
      request.layers ?? null,
      block.z,
      block.x,
      block.y,
      // Lưới 3857 không có mức âm: khối của mức 0, 1 và 2 là cùng một ô, chia khác nhau.
      block.tiles,
    ]);
  }

  private imageKey(
    repoId: number,
    request: RasterRequest,
    georef: Georef | null,
    cell: { readonly x: number; readonly y: number },
    digest: string,
  ): string {
    return sha256([
      RENDERER_VERSION,
      repoId,
      request.crs,
      placeKey(request.crs, georef),
      request.theme,
      request.z,
      cell.x,
      cell.y,
      digest,
    ]);
  }

  /** Nội dung mọi ô của khối chứa `request`, theo thứ tự của `blockCells`. */
  private async cells(
    listKey: string,
    repoId: number,
    resolved: ResolvedRef,
    request: RasterRequest,
    georef: Georef | null,
  ): Promise<readonly CellEntry[]> {
    const stored = await this.cache.get(listKey);
    const known = stored === undefined ? undefined : parseCells(stored, blockOf(request).tiles ** 2);
    if (known !== undefined) return known;

    let run = this.runningCells.get(listKey);
    if (run === undefined) {
      run = this.buildCells(listKey, repoId, resolved, request, georef).finally(() => {
        this.runningCells.delete(listKey);
      });
      this.runningCells.set(listKey, run);
    }
    return run;
  }

  private async buildCells(
    listKey: string,
    repoId: number,
    resolved: ResolvedRef,
    request: RasterRequest,
    georef: Georef | null,
  ): Promise<readonly CellEntry[]> {
    const snapshot = await snapshotOf(this.pool, repoId, resolved.tree);
    const index = await objectBoxesOf(this.pool, repoId, snapshot, request.crs, georef);
    const cells: CellEntry[] = [];
    for (const members of cellMembers(index, blockArea(request), request.layers)) {
      if (members.length === 0) {
        cells.push({ count: 0, digest: '' });
        continue;
      }
      cells.push({ count: members.length, digest: cellDigest(index, members, snapshot.layers) });
      // Ô toàn cảnh có hàng trăm nghìn object: nhường vòng lặp sự kiện giữa hai ô.
      await setImmediate();
    }
    // Khối trống: tính lại chỉ là một lượt duyệt bộ nhớ, không đáng giữ tệp.
    if (cells.some((cell) => cell.count > 0)) await this.cache.set(listKey, Buffer.from(JSON.stringify(cells)));
    return cells;
  }

  private async limited<T>(work: () => Promise<T>): Promise<T> {
    if (this.active >= MAX_ACTIVE_BLOCKS) await new Promise<void>((resolve) => this.waiting.push(resolve));
    else this.active += 1;
    try {
      return await work();
    } finally {
      // Nhường thẳng chỗ cho người chờ kế tiếp, `active` không đổi.
      const next = this.waiting.shift();
      if (next === undefined) this.active -= 1;
      else next();
    }
  }

  /** Ảnh của mọi ô trong khối: lấy ô đã có trong cache, chỉ vẽ các ô còn thiếu. */
  private async block(
    repoId: number,
    resolved: ResolvedRef,
    request: RasterRequest,
    georef: Georef | null,
    cells: readonly CellEntry[],
  ): Promise<Block> {
    const keys = blockCells(request).map((cell, position) =>
      this.imageKey(repoId, request, georef, cell, (cells[position] as CellEntry).digest),
    );
    const images: Array<Uint8Array | null> = cells.map(() => null);
    const wanted = cells.map(() => false);
    await Promise.all(
      cells.map(async ({ count }, position) => {
        if (count === 0) return;
        const body = await this.cache.get(keys[position] as string);
        if (body === undefined) wanted[position] = true;
        else images[position] = body.length === 0 ? null : body;
      }),
    );
    if (!wanted.includes(true)) return images;

    const snapshot = await snapshotOf(this.pool, repoId, resolved.tree);
    const index = await objectBoxesOf(this.pool, repoId, snapshot, request.crs, georef);
    const area = blockArea(request);
    const members = new Set(
      cellMembers(index, area, request.layers).flatMap((cell, position) => (wanted[position] === true ? cell : [])),
    );
    const candidates = Array.from(members, (member): TileCandidate => {
      const { layer, blob } = index.entries[member] as { readonly layer: string; readonly blob: string };
      return { oid: index.oids[member] as string, layer, hash: blob };
    });
    const { left, top, span, tiles } = area;
    const groups = await this.groups(repoId, snapshot, candidates, {
      crs: request.crs,
      georef,
      styleOf: (key, layer, tail) => drawStyle(key, layer, tail.props, request.theme),
      span,
      // Luôn là cả khối, kể cả khi chỉ vẽ một ô: chỗ cắt và nhịp nét đứt phải khớp với ô đã vẽ lần trước.
      bounds: [left, top - span * tiles, left + span * tiles, top],
    });
    const drawn: Block =
      groups.length === 0
        ? images
        : await this.workers.draw({
            tilePixels: RASTER_PIXELS,
            blockTiles: tiles,
            left,
            top,
            pixelsPerUnit: RASTER_PIXELS / span,
            groups,
            wanted,
          });
    await Promise.all(
      wanted.map(async (needed, position) => {
        if (!needed) return;
        const image = drawn[position] ?? null;
        images[position] = image;
        await this.cache.set(keys[position] as string, image ?? new Uint8Array(0));
      }),
    );
    return images;
  }

  /**
   * Hình của vùng cần vẽ, gộp theo kiểu vẽ, layer sau chồng lên layer trước như web.
   * Text và MText là điểm đặt chữ nên thành một chấm: ở mức còn dùng ảnh, chữ
   * trong bản vẽ chỉ cao một hai điểm ảnh.
   */
  private async groups(
    repoId: number,
    snapshot: RepoSnapshot,
    candidates: readonly TileCandidate[],
    { crs, georef, styleOf, span, bounds }: DrawArea,
  ): Promise<DrawGroup[]> {
    if (candidates.length === 0) return [];

    // Hai object cùng blob, cùng layer vẽ ra cùng một nét.
    const drawn = new Map<string, { readonly layer: string; readonly hash: string }>();
    for (const { layer, hash } of candidates) drawn.set(`${hash}${layer}`, { layer, hash });
    const items = [...drawn.values()];

    const [minX, minY, maxX, maxY] = bounds;
    const pad = span * CLIP_MARGIN;
    const result = await queryWithoutParallel<{ layer: string; tail: string; data: Buffer; areas: Buffer }>(
      this.pool,
      `WITH src AS MATERIALIZED (
         SELECT t.layer, t.ord, ${bodyTailSql('o.body')} AS tail,
                ST_Force2D(${geometryInTileCrs('g.geom', georef, crs)}) AS geom
           FROM unnest($2::text[], $3::text[]) WITH ORDINALITY AS t(layer, hash, ord)
           JOIN blob_geom g ON g.repo_id = $1 AND g.hash = t.hash
           JOIN objects o ON o.repo_id = $1 AND o.hash = t.hash
       ),
       sized AS (
         SELECT layer, ord, tail, geom,
                GREATEST(ST_XMax(geom) - ST_XMin(geom), ST_YMax(geom) - ST_YMin(geom)) AS extent
           FROM src
       ),
       shaped AS MATERIALIZED (
         SELECT layer, ord, tail,
                CASE WHEN extent < $4::float8 THEN 0 ELSE ST_Area(geom) END AS area,
                CASE WHEN extent < $4::float8
                       THEN ST_MakePoint((ST_XMin(geom) + ST_XMax(geom)) / 2, (ST_YMin(geom) + ST_YMax(geom)) / 2)
                     WHEN extent > $6::float8
                       THEN ST_ClipByBox2D(ST_Simplify(geom, $5::float8, true),
                                           ST_MakeBox2D(ST_MakePoint($7::float8, $8::float8), ST_MakePoint($9::float8, $10::float8)))
                     ELSE ST_Simplify(geom, $5::float8, true) END AS geom
           FROM sized
       )
       SELECT layer, tail, string_agg(ST_AsBinary(geom, 'NDR'), ''::bytea) AS data,
              string_agg(float8send(area), ''::bytea) AS areas
         FROM shaped
        WHERE geom IS NOT NULL AND NOT ST_IsEmpty(geom)
        GROUP BY layer, tail, ord / ${ROWS_PER_CHUNK}`,
      [
        repoId,
        items.map((item) => item.layer),
        items.map((item) => item.hash),
        span / PIXEL_DIVISOR,
        span / SIMPLIFY_DIVISOR,
        span * CLIP_SPANS,
        minX - pad,
        minY - pad,
        maxX + pad,
        maxY + pad,
      ],
    );

    const rows = [...result.rows].sort((a, b) =>
      a.layer !== b.layer ? (a.layer < b.layer ? -1 : 1) : a.tail < b.tail ? -1 : a.tail > b.tail ? 1 : 0,
    );
    const groups: Array<DrawGroup & { readonly data: Uint8Array[]; readonly areas: Uint8Array[] }> = [];
    let previous = '';
    for (const row of rows) {
      const style = styleOf(row.layer, snapshot.layers[row.layer], parseBodyTail(row.tail));
      const key = JSON.stringify([row.layer, style]);
      const last = groups[groups.length - 1];
      if (last !== undefined && key === previous) {
        last.data.push(row.data);
        last.areas.push(row.areas);
      } else groups.push({ ...style, data: [row.data], areas: [row.areas] });
      previous = key;
    }
    return groups;
  }
}

/** Màu, nét, độ dày của một object: cùng quy tắc với `web/src/lib/tileStyle.ts`. */
export function drawStyle(
  layerKey: string,
  layer: LayerInfo | undefined,
  props: { readonly color?: unknown; readonly linetype?: unknown; readonly lineweight?: unknown },
  theme: RasterTheme,
): Style {
  const dark = theme === 'dark';
  const surface = { dark, background: dark ? DARK_BACKGROUND : LIGHT_BACKGROUND };
  const layerProps = (layer?.props ?? {}) as { readonly color?: unknown; readonly linetype?: unknown };
  const layerLinetype = typeof layerProps.linetype === 'string' ? layerProps.linetype : 'continuous';
  const linetype = typeof props.linetype === 'string' ? props.linetype : 'bylayer';
  return {
    color: displayColor(hasOwnColor(props.color) ? props.color : layerProps.color, layerKey, surface),
    fillAlpha: POLYGON_FILL_ALPHA,
    width: lineweightToWidth(typeof props.lineweight === 'string' ? props.lineweight : undefined),
    dash: linetypeToDash(resolveLinetype(linetype, layerLinetype)) ?? [],
  };
}

/** Nét của ảnh thu nhỏ (px của ảnh); thẻ trên web hiện ảnh nhỏ đi khoảng một nửa. */
const THUMBNAIL_STROKE = 1.5;
const THUMBNAIL_FILL_ALPHA = 0.25;
/** Hình chỉ là một điểm, vẽ thành chấm. */
const DOT_TYPES: ReadonlySet<string> = new Set(['Point', 'Text', 'MText']);

/** Cạnh của chấm: càng ít object càng to, để mọi chấm cộng lại không phủ quá khoảng một phần bảy ảnh. */
function dotSize(objectCount: number): number {
  return Math.min(12, Math.max(THUMBNAIL_STROKE, 200 / Math.sqrt(objectCount)));
}

/** Bảng màu xếp lặp theo từng này nhóm sắc: hai chỉ số cách nhau đúng ngần ấy thì gần như cùng màu. */
const HUE_FAMILIES = 6;

function categoryColor(layerKey: string): string {
  return LAYER_FALLBACK_PALETTE[paletteIndex(layerKey, LAYER_FALLBACK_PALETTE.length)] as string;
}

/**
 * Màu phân loại của các layer có trong ảnh. Layer không đặt màu giữ đúng màu
 * trên bản đồ; layer ACI 7 bắt đầu từ màu theo khóa, trùng nhóm sắc với layer
 * khác thì lấy màu kế tiếp trong bảng, để ảnh ít layer không ra một sắc.
 */
export function categoryColors(
  layerKeys: ReadonlySet<string>,
  layers: Readonly<Record<string, LayerInfo>>,
): ReadonlyMap<string, string> {
  const size = LAYER_FALLBACK_PALETTE.length;
  const colorOf = (key: string): unknown => (layers[key]?.props as { readonly color?: unknown } | undefined)?.color;
  const taken = new Set<number>();
  const out = new Map<string, string>();
  const take = (key: string, index: number): void => {
    taken.add(index);
    out.set(key, LAYER_FALLBACK_PALETTE[index] as string);
  };
  const keys = [...layerKeys].sort();
  for (const key of keys) if (!hasOwnColor(colorOf(key))) take(key, paletteIndex(key, size));
  for (const key of keys) {
    if (colorOf(key) !== 'aci:7') continue;
    const first = paletteIndex(key, size);
    const order = Array.from({ length: size }, (_, step) => (first + step) % size);
    const families = new Set([...taken].map((index) => index % HUE_FAMILIES));
    take(
      key,
      order.find((index) => !families.has(index % HUE_FAMILIES)) ?? order.find((index) => !taken.has(index)) ?? first,
    );
  }
  return out;
}

/**
 * Kiểu vẽ của ảnh thu nhỏ: như `drawStyle` nhưng ACI 7 (mặc định của AutoCAD)
 * lấy màu phân loại theo layer như layer không đặt màu, và nét mảnh đều nhau.
 */
export function thumbnailStyle(
  layerKey: string,
  layer: LayerInfo | undefined,
  tail: BodyTail,
  theme: RasterTheme,
  category: string,
  objectCount: number,
): Style {
  const layerProps = (layer?.props ?? {}) as { readonly color?: unknown };
  const own = tail.props.color;
  const style = drawStyle(layerKey, layer, tail.props, theme);
  const isDefault = (hasOwnColor(own) ? own : layerProps.color) === 'aci:7';
  return {
    ...style,
    color: isDefault ? ensureContrast(category, theme === 'dark' ? DARK_BACKGROUND : LIGHT_BACKGROUND) : style.color,
    fillAlpha: THUMBNAIL_FILL_ALPHA,
    width: DOT_TYPES.has(tail.type) ? dotSize(objectCount) : THUMBNAIL_STROKE,
  };
}
