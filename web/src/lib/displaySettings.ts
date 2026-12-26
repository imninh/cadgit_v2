import {useCallback, useEffect, useState} from 'react';

import {LAYER_FALLBACK_PALETTE, ensureContrast, layerBackground, layerDisplayColor} from './layerColor';
import type {LayerColorInput, LayerColorOptions} from './layerColor';

/**
 * Tùy chỉnh hiển thị của người đang xem: màu, độ trong suốt, chữ theo
 * layer và ẩn theo kiểu hình. Chỉ nằm ở `localStorage` của trình duyệt theo
 * từng kho; không gửi lên server, không đổi dữ liệu hay mã băm. Ý tưởng lấy từ
 * trang settings của GeoVCS.
 */

/** Bảng màu để chọn: dùng lại bảng 16 màu phân loại của layer. */
export const DISPLAY_PALETTE: readonly string[] = LAYER_FALLBACK_PALETTE;

export const DEFAULT_OPACITY = 100;

export interface LayerDisplay {
  /** Màu thay thế (một màu trong `DISPLAY_PALETTE`); thiếu thì dùng màu AutoCAD của layer. */
  color?: string;
  /** Độ đục 0 đến 100; thiếu thì 100. */
  opacity?: number;
  /** true thì ẩn object chữ (Text, MText) của layer. */
  hideText?: boolean;
}

export interface DisplaySettings {
  layers: Readonly<Record<string, LayerDisplay>>;
  /** Kiểu hình bị ẩn (giá trị `type` của object, ví dụ `Line`). */
  hiddenTypes: readonly string[];
}

/** `color: null` là trả về màu AutoCAD của layer. */
export interface LayerDisplayPatch {
  color?: string | null;
  opacity?: number;
  hideText?: boolean;
}

export const EMPTY_DISPLAY: DisplaySettings = {layers: {}, hiddenTypes: []};

export function displayStorageKey(owner: string, repo: string): string {
  return `cadgit.display.${owner}/${repo}`;
}

const TEXT_TYPES: ReadonlySet<string> = new Set(['Text', 'MText']);

export function isTextType(type: string): boolean {
  return TEXT_TYPES.has(type);
}

/** Bỏ các trường bằng mặc định; rỗng thì trả `null`. */
function compact(value: LayerDisplay): LayerDisplay | null {
  const out: LayerDisplay = {};
  if (value.color !== undefined && DISPLAY_PALETTE.includes(value.color)) out.color = value.color;
  if (value.opacity !== undefined && Number.isFinite(value.opacity)) {
    const clamped = Math.min(100, Math.max(0, Math.round(value.opacity)));
    if (clamped !== DEFAULT_OPACITY) out.opacity = clamped;
  }
  if (value.hideText === true) out.hideText = true;
  return Object.keys(out).length === 0 ? null : out;
}

/** Đọc chuỗi đã lưu; dữ liệu hỏng hay lạ thì bỏ phần hỏng, không ném lỗi. */
export function parseDisplaySettings(raw: string | null): DisplaySettings {
  if (raw === null) return EMPTY_DISPLAY;
  let data: unknown;
  try {
    data = JSON.parse(raw);
  } catch {
    return EMPTY_DISPLAY;
  }
  if (typeof data !== 'object' || data === null) return EMPTY_DISPLAY;
  const record = data as Record<string, unknown>;
  const layers: Record<string, LayerDisplay> = {};
  if (typeof record.layers === 'object' && record.layers !== null) {
    for (const [key, value] of Object.entries(record.layers as Record<string, unknown>)) {
      if (typeof value !== 'object' || value === null) continue;
      const item = value as Record<string, unknown>;
      const cleaned = compact({
        color: typeof item.color === 'string' ? item.color : undefined,
        opacity: typeof item.opacity === 'number' ? item.opacity : undefined,
        hideText: item.hideText === true,
      });
      if (cleaned !== null) layers[key] = cleaned;
    }
  }
  const hiddenTypes = Array.isArray(record.hiddenTypes)
    ? [...new Set(record.hiddenTypes.filter((item): item is string => typeof item === 'string' && item !== ''))]
    : [];
  return {layers, hiddenTypes};
}

export function loadDisplaySettings(owner: string, repo: string): DisplaySettings {
  try {
    if (typeof window === 'undefined') return EMPTY_DISPLAY;
    return parseDisplaySettings(window.localStorage.getItem(displayStorageKey(owner, repo)));
  } catch {
    return EMPTY_DISPLAY;
  }
}

/** Không còn gì tùy chỉnh thì xóa khóa thay vì lưu bản rỗng. */
export function saveDisplaySettings(owner: string, repo: string, settings: DisplaySettings): void {
  try {
    if (typeof window === 'undefined') return;
    const key = displayStorageKey(owner, repo);
    if (!hasCustomization(settings)) window.localStorage.removeItem(key);
    else window.localStorage.setItem(key, JSON.stringify(settings));
  } catch {
    // localStorage bị chặn (chế độ riêng tư, hết dung lượng): chỉ mất lựa chọn giữa các phiên.
  }
}

export function layerDisplayOf(settings: DisplaySettings, layerKey: string): LayerDisplay {
  return settings.layers[layerKey] ?? {};
}

export function isLayerCustomized(settings: DisplaySettings, layerKey: string): boolean {
  return settings.layers[layerKey] !== undefined;
}

export function hasCustomization(settings: DisplaySettings): boolean {
  return Object.keys(settings.layers).length > 0 || settings.hiddenTypes.length > 0;
}

/** Số layer đang khác mặc định (để hiện trên nút đặt lại cả kho). */
export function customizedLayerCount(settings: DisplaySettings): number {
  return Object.keys(settings.layers).length;
}

/** Gộp thay đổi vào một layer; về hết mặc định thì layer rời khỏi danh sách. */
export function setLayerDisplay(
  settings: DisplaySettings,
  layerKey: string,
  patch: LayerDisplayPatch,
): DisplaySettings {
  const current = layerDisplayOf(settings, layerKey);
  const merged: LayerDisplay = {...current};
  if (patch.color !== undefined) {
    if (patch.color === null) delete merged.color;
    else merged.color = patch.color;
  }
  if (patch.opacity !== undefined) merged.opacity = patch.opacity;
  if (patch.hideText !== undefined) merged.hideText = patch.hideText;
  const cleaned = compact(merged);
  const layers = {...settings.layers};
  if (cleaned === null) delete layers[layerKey];
  else layers[layerKey] = cleaned;
  return {...settings, layers};
}

export function resetLayerDisplay(settings: DisplaySettings, layerKey: string): DisplaySettings {
  if (settings.layers[layerKey] === undefined) return settings;
  const layers = {...settings.layers};
  delete layers[layerKey];
  return {...settings, layers};
}

/** Trả cả kho về mặc định: bỏ tùy chỉnh mọi layer và hiện lại mọi kiểu hình. */
export function resetAllDisplay(): DisplaySettings {
  return EMPTY_DISPLAY;
}

export function setTypeHidden(settings: DisplaySettings, type: string, hidden: boolean): DisplaySettings {
  const has = settings.hiddenTypes.includes(type);
  if (hidden === has) return settings;
  return {
    ...settings,
    hiddenTypes: hidden ? [...settings.hiddenTypes, type] : settings.hiddenTypes.filter(item => item !== type),
  };
}

/** Một object có được vẽ theo tùy chỉnh không (không tính bật/tắt layer). */
export function isFeatureShown(settings: DisplaySettings, layerKey: string, type: string): boolean {
  if (settings.hiddenTypes.includes(type)) return false;
  if (isTextType(type) && settings.layers[layerKey]?.hideText === true) return false;
  return true;
}

export interface TypeCount {
  type: string;
  count: number;
}

/** Số object theo kiểu hình, nhiều trước, hòa thì theo tên. */
export function countByType(rows: readonly {entityType: string}[]): TypeCount[] {
  const counts = new Map<string, number>();
  for (const row of rows) counts.set(row.entityType, (counts.get(row.entityType) ?? 0) + 1);
  return [...counts.entries()]
    .map(([type, count]) => ({type, count}))
    .sort((left, right) => right.count - left.count || left.type.localeCompare(right.type));
}

/** Màu thật của layer sau tùy chỉnh (vẫn qua kiểm tra tương phản với nền). */
export function effectiveLayerColor(
  layer: LayerColorInput,
  settings: DisplaySettings,
  options: LayerColorOptions = {},
): string {
  const custom = settings.layers[layer.key]?.color;
  if (custom === undefined) return layerDisplayColor(layer, options);
  return ensureContrast(custom, layerBackground(options));
}

/** Độ đục 0..1 của layer trên bản đồ. */
export function layerOpacity(settings: DisplaySettings, layerKey: string): number {
  const value = settings.layers[layerKey]?.opacity;
  return (value === undefined ? DEFAULT_OPACITY : value) / 100;
}

/** State tùy chỉnh theo kho, đọc và ghi `localStorage` (ghi mỗi lần đổi). */
export function useDisplaySettings(
  owner: string,
  repo: string,
): [DisplaySettings, (update: (previous: DisplaySettings) => DisplaySettings) => void] {
  const [settings, setSettings] = useState(() => loadDisplaySettings(owner, repo));
  useEffect(() => {
    setSettings(loadDisplaySettings(owner, repo));
  }, [owner, repo]);
  const change = useCallback(
    (update: (previous: DisplaySettings) => DisplaySettings) => {
      setSettings(previous => {
        const next = update(previous);
        if (next !== previous) saveDisplaySettings(owner, repo, next);
        return next;
      });
    },
    [owner, repo],
  );
  return [settings, change];
}
