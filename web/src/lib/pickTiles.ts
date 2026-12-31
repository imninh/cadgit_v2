import type RenderFeature from 'ol/render/Feature';

/** Vị trí ô theo lưới OpenLayers: z, x, y. */
export type TileCoord = readonly [number, number, number];

/** Ô ảnh có quá chừng này object thì không tải id và hình của ô; bấm vẫn hỏi `/identify`. */
export const PICK_TILE_OBJECTS = 1000;
/** Con trỏ ở trong một ô chừng này (ms) mới tải, để lướt qua nhiều ô không sinh yêu cầu nào. */
export const PICK_REST_MS = 150;
/**
 * Dữ liệu một ô vượt mức này (byte, đã giải nén; khoảng 28.000 hình) thì bỏ. `PICK_TILE_OBJECTS` đếm
 * object, còn một khối chèn có thể mang hàng nghìn hình.
 */
export const PICK_TILE_BYTES = 2_000_000;
/** Số ô giữ trong bộ nhớ. */
const KEPT_TILES = 24;

interface Loading {
  readonly url: string;
  readonly controller: AbortController;
  readonly timer: ReturnType<typeof setTimeout>;
}

/** Đọc thân trả lời; quá `limit` byte thì dừng tải và trả `null`. */
export async function readUpTo(response: Response, limit: number): Promise<ArrayBuffer | null> {
  if (response.body === null) return new ArrayBuffer(0);
  const reader = response.body.getReader();
  const chunks: Uint8Array[] = [];
  let size = 0;
  for (let next = await reader.read(); !next.done; next = await reader.read()) {
    size += next.value.byteLength;
    if (size > limit) {
      await reader.cancel();
      return null;
    }
    chunks.push(next.value);
  }
  const bytes = new Uint8Array(size);
  let offset = 0;
  for (const chunk of chunks) {
    bytes.set(chunk, offset);
    offset += chunk.byteLength;
  }
  return bytes.buffer;
}

/**
 * Id và hình của các ô ảnh thưa, khóa là URL ô ảnh nên đổi label là khóa khác.
 * Mỗi lúc chỉ chờ hoặc tải một ô.
 */
export class PickTiles {
  private readonly counts = new Map<string, number>();
  private readonly tiles = new Map<string, readonly RenderFeature[]>();
  /** Ô có dữ liệu quá nặng: coi như ô dày, không tải lại. */
  private readonly heavy = new Set<string>();
  private loading: Loading | null = null;
  /** Ô vừa tải lỗi: không thử lại cho tới khi con trỏ sang ô khác. */
  private failed: string | null = null;

  constructor(
    /** Trả `null` khi dữ liệu của ô quá nặng (`PICK_TILE_BYTES`). */
    private readonly load: (imageUrl: string, coord: TileCoord, signal: AbortSignal) => Promise<RenderFeature[] | null>,
  ) {}

  /** Ghi header `Cadgit-Object-Count` của ô ảnh. */
  setCount(imageUrl: string, header: string | null): void {
    if (header !== null && /^\d+$/.test(header)) this.counts.set(imageUrl, Number(header));
  }

  /** Số object của ô; `null` là không biết. */
  countOf(imageUrl: string): number | null {
    return this.counts.get(imageUrl) ?? null;
  }

  /** Ô có object và đủ nhẹ để tải khi con trỏ dừng. */
  isLoadable(imageUrl: string): boolean {
    const count = this.countOf(imageUrl);
    return count !== null && count > 0 && count <= PICK_TILE_OBJECTS && !this.heavy.has(imageUrl);
  }

  featuresOf(imageUrl: string): readonly RenderFeature[] | undefined {
    return this.tiles.get(imageUrl);
  }

  /** Con trỏ đang ở trong ô: hẹn giờ tải ô đó, bỏ ô đang chờ trước đó. */
  rest(imageUrl: string, coord: TileCoord, onReady: () => void): void {
    if (this.loading?.url === imageUrl) return;
    this.cancel();
    if (this.failed === imageUrl) return;
    this.failed = null;
    const controller = new AbortController();
    const {signal} = controller;
    const timer = setTimeout(() => {
      this.load(imageUrl, coord, signal)
        .then(features => {
          if (signal.aborted) return;
          this.loading = null;
          if (features === null) {
            this.heavy.add(imageUrl);
            return;
          }
          this.keep(imageUrl, features);
          onReady();
        })
        .catch(() => {
          // Không báo lỗi: rê chuột chỉ là tiện ích, bấm vào ô này vẫn hỏi `/identify`.
          if (signal.aborted) return;
          this.loading = null;
          this.failed = imageUrl;
        });
    }, PICK_REST_MS);
    this.loading = {url: imageUrl, controller, timer};
  }

  /** Con trỏ sang một ô không cần tải (đã có, trống, dày hay chưa biết): ô lỗi trước đó được thử lại. */
  skip(): void {
    this.cancel();
    this.failed = null;
  }

  /** Bỏ hẹn giờ và yêu cầu đang chạy. */
  cancel(): void {
    if (this.loading === null) return;
    clearTimeout(this.loading.timer);
    this.loading.controller.abort();
    this.loading = null;
  }

  private keep(imageUrl: string, features: readonly RenderFeature[]): void {
    this.tiles.set(imageUrl, features);
    if (this.tiles.size <= KEPT_TILES) return;
    const oldest = this.tiles.keys().next();
    if (oldest.done !== true) this.tiles.delete(oldest.value);
  }
}
