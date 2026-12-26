import {DiffAddedIcon, DiffModifiedIcon, DiffRemovedIcon, DiffRenamedIcon} from '@primer/octicons-react';

import type {Change, DiffGeoJSON} from '../api/client';
import {translate} from '../i18n/LocaleContext';

/**
 * Kiểu tập diff và cách thể hiện (quy tắc giao diện §7.3: không chỉ
 * dựa vào màu — mỗi loại có màu + nét + biểu tượng + nhãn chữ).
 *
 * Màu lấy từ thang Primer đã công bố (bản light), gom một chỗ như ngoại lệ
 * palette (giống `aciPalette.ts`): canvas bản đồ cần chuỗi màu cụ thể, không
 * dùng được biến CSS.
 */
export type DiffKind = 'added' | 'removed' | 'modifiedOld' | 'modifiedNew' | 'moved';

export interface DiffKindStyle {
  stroke: string;
  dash?: number[];
  width: number;
  /** Nhãn chữ theo ngôn ngữ đang chọn (getter, đọc lúc render). */
  readonly label: string;
  icon: typeof DiffAddedIcon;
}

export const DIFF_STYLE: Record<DiffKind, DiffKindStyle> = {
  added: {stroke: '#1A7F37', width: 3, get label() { return translate('history.diff.added'); }, icon: DiffAddedIcon},
  removed: {stroke: '#CF222E', dash: [6, 4], width: 3, get label() { return translate('history.diff.removed'); }, icon: DiffRemovedIcon},
  modifiedOld: {stroke: '#6E7781', dash: [6, 4], width: 2, get label() { return translate('history.diff.modifiedOld'); }, icon: DiffModifiedIcon},
  modifiedNew: {stroke: '#BC4C00', width: 3, get label() { return translate('history.diff.modifiedNew'); }, icon: DiffModifiedIcon},
  moved: {stroke: '#0969DA', width: 3, get label() { return translate('history.diff.moved'); }, icon: DiffRenamedIcon},
};

export type ChangeKind = 'add' | 'delete' | 'modify' | 'move';

/** Nhãn + biểu tượng cho một dòng thay đổi (theo `Change.change`). */
export function changePresentation(change: ChangeKind): {label: string; icon: typeof DiffAddedIcon} {
  switch (change) {
    case 'add':
      return {label: DIFF_STYLE.added.label, icon: DIFF_STYLE.added.icon};
    case 'delete':
      return {label: DIFF_STYLE.removed.label, icon: DIFF_STYLE.removed.icon};
    case 'modify':
      return {label: DIFF_STYLE.modifiedNew.label, icon: DIFF_STYLE.modifiedNew.icon};
    case 'move':
      return {label: DIFF_STYLE.moved.label, icon: DIFF_STYLE.moved.icon};
  }
}

const DIFF_KINDS: readonly DiffKind[] = ['modifiedNew', 'modifiedOld', 'added', 'removed', 'moved'];
const CHANGE_OF: Record<DiffKind, ChangeKind> = {
  added: 'add',
  removed: 'delete',
  modifiedOld: 'modify',
  modifiedNew: 'modify',
  moved: 'move',
};

/** Các tập có hình trong diff (cho chú giải). */
export function diffKindsOf(diff: DiffGeoJSON): Set<DiffKind> {
  return new Set(DIFF_KINDS.filter(kind => (diff[kind]?.features ?? []).length > 0));
}

/** Thay đổi của `oid` đọc từ hình của diff: đủ để hiện khi dòng của nó chưa tải về. */
export function changeInDiff(diff: DiffGeoJSON, oid: string): Change | null {
  for (const kind of DIFF_KINDS) {
    const found = (diff[kind]?.features ?? []).find(feature => feature.properties?.oid === oid);
    if (found === undefined) continue;
    const {layer, type} = found.properties as {layer?: string; type?: string};
    const change = CHANGE_OF[kind];
    return {
      oid,
      change,
      type,
      ...(change === 'delete' ? {oldLayer: layer ?? null, newLayer: null} : {oldLayer: null, newLayer: layer ?? null}),
    };
  }
  return null;
}
