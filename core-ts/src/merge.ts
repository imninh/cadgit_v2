/**
 * Gộp ba chiều theo object, gộp nội dung object và giải xung đột
 * (`spec/protocol.md` §6, §6.9 và §6.10).
 *
 * Hàm thuần, làm việc trên **snapshot** (`spec/format.md` §7.5), không đụng tới
 * cây hay mạng. Cả `core-ts` và `CadGit.Core` phải cài đặt giống hệt nhau.
 *
 * Mỗi `oid` là một cặp hai thành phần độc lập: `layer` và `blob`. "Vắng" cũng là
 * một giá trị trong phép so ba chiều.
 */

import { canonicalize, compareCodePoints, parseCanonical } from './canonical.js';
import { hasVertices, storedBlobEntitySchema, type BlobEntity } from './entities.js';
import { badObject, badSchema, CoreError } from './errors.js';
import { hashObject } from './hash.js';
import { validateSnapshot, type LayerInfo, type Snapshot } from './snapshot.js';

/** Trạng thái của một object trong snapshot. */
export interface ObjectState {
  readonly layer: string;
  readonly blob: string;
}

/** Loại xung đột. */
export type ConflictKind =
  | 'add-add'
  | 'delete-edit'
  | 'edit-delete'
  | 'edit-edit'
  | 'layer-layer'
  | 'layer-props';

/** Một xung đột. */
export interface Conflict {
  /** `oid` của object xung đột; `null` với xung đột `layer-props`. */
  readonly oid: string | null;
  /** KEY của layer xung đột; `null` với xung đột của object. */
  readonly layer: string | null;
  readonly kind: ConflictKind;
  readonly base: ObjectState | LayerInfo | null;
  readonly ours: ObjectState | LayerInfo | null;
  readonly theirs: ObjectState | LayerInfo | null;
}

/** Kết quả gộp. */
export interface MergeResult {
  readonly merged: Snapshot;
  readonly conflicts: Conflict[];
}

/** Một blob mới do gộp nội dung sinh ra. */
export interface MergedBlob {
  readonly hash: string;
  readonly body: string;
}

/** Kết quả gộp nội dung (`spec/protocol.md` §6.10). */
export interface ContentMergeResult extends MergeResult {
  /** Blob chưa có ở `base`, `ours`, `theirs`; không lặp, sắp tăng theo `hash`. */
  readonly blobs: MergedBlob[];
}

/** Lựa chọn khi giải xung đột (`spec/protocol.md` §6.9). */
export type ConflictChoice = 'keep-ours' | 'take-theirs' | 'keep-both';

function invalidSnapshot(message: string, details: Readonly<Record<string, unknown>> = {}): CoreError {
  return new CoreError('invalid_snapshot', message, details);
}

function sameState(
  a: ObjectState | LayerInfo | null | undefined,
  b: ObjectState | LayerInfo | null | undefined,
): boolean {
  if (a === undefined || a === null || b === undefined || b === null) {
    return (a === undefined || a === null) && (b === undefined || b === null);
  }
  if (isObjectState(a) && isObjectState(b)) {
    return a.layer === b.layer && a.blob === b.blob;
  }
  if (!isObjectState(a) && !isObjectState(b)) {
    return (
      a.name === b.name &&
      a.props.color === b.props.color &&
      a.props.linetype === b.props.linetype &&
      a.props.lineweight === b.props.lineweight &&
      (a.props.description ?? '') === (b.props.description ?? '')
    );
  }
  return false;
}

function isObjectState(value: ObjectState | LayerInfo): value is ObjectState {
  return 'blob' in value;
}

function sameLayerInfo(a: LayerInfo, b: LayerInfo): boolean {
  return (
    a.name === b.name &&
    a.props.color === b.props.color &&
    a.props.linetype === b.props.linetype &&
    a.props.lineweight === b.props.lineweight &&
    (a.props.description ?? '') === (b.props.description ?? '')
  );
}

/** Kết quả của phép so ba chiều cho MỘT thành phần (`spec/protocol.md` §6.2). */
type ComponentResult<T> =
  | { readonly kind: 'value'; readonly value: T }
  | { readonly kind: 'absent' }
  | { readonly kind: 'conflict' };

/** So sánh hai giá trị có thể vắng; "vắng" cũng là một giá trị. */
function equalValue<T>(
  a: T | undefined,
  b: T | undefined,
  equals: (x: T, y: T) => boolean,
): boolean {
  if (a === undefined || b === undefined) return a === b;
  return equals(a, b);
}

/**
 * Quy tắc ba chiều cho một thành phần (`spec/protocol.md` §6.2).
 *
 * "Vắng" cũng là một giá trị, nên ba trường đều có thể vắng. So sánh theo
 * **giá trị** (`equals`), không theo tham chiếu: hai snapshot có thể dùng cùng
 * một đối tượng JavaScript hay hai đối tượng khác nhau nhưng cùng nội dung.
 */
function mergeComponent<T>(
  base: T | undefined,
  ours: T | undefined,
  theirs: T | undefined,
  equals: (a: T, b: T) => boolean,
): ComponentResult<T> {
  if (equalValue(ours, theirs, equals)) {
    return ours === undefined ? { kind: 'absent' } : { kind: 'value', value: ours };
  }
  if (equalValue(ours, base, equals)) {
    return theirs === undefined ? { kind: 'absent' } : { kind: 'value', value: theirs };
  }
  if (equalValue(theirs, base, equals)) {
    return ours === undefined ? { kind: 'absent' } : { kind: 'value', value: ours };
  }
  return { kind: 'conflict' };
}

/**
 * Gộp ba chiều ba snapshot (`spec/protocol.md` §6.2–§6.5).
 *
 * Hàm thuần: **không** sửa các snapshot đầu vào.
 */
export function mergeSnapshots(base: Snapshot, ours: Snapshot, theirs: Snapshot): MergeResult {
  const baseSnapshot = validateSnapshot(base);
  const oursSnapshot = validateSnapshot(ours);
  const theirsSnapshot = validateSnapshot(theirs);

  const mergedLayers: Record<string, LayerInfo> = {};
  const mergedObjects: Record<string, ObjectState> = {};
  const conflicts: Conflict[] = [];

  // ---------------------------------------------------------------- layer
  const layerKeys = new Set([
    ...Object.keys(baseSnapshot.layers),
    ...Object.keys(oursSnapshot.layers),
    ...Object.keys(theirsSnapshot.layers),
  ]);

  for (const key of [...layerKeys].sort(compareCodePoints)) {
    const baseInfo = baseSnapshot.layers[key];
    const ourInfo = oursSnapshot.layers[key];
    const theirInfo = theirsSnapshot.layers[key];

    // §6.4: phiên bản 1 không có thao tác gỡ layer khỏi theo dõi, nên một layer
    // có ở base mà vắng ở một bên là dữ liệu không hợp lệ.
    if (baseInfo !== undefined && (ourInfo === undefined || theirInfo === undefined)) {
      throw invalidSnapshot('layer bi gỡ khoi theo doi o mot ben', { layer: key });
    }

    const result = mergeComponent(baseInfo, ourInfo, theirInfo, sameLayerInfo);
    if (result.kind === 'conflict') {
      conflicts.push({
        oid: null,
        layer: key,
        kind: 'layer-props',
        base: baseInfo ?? null,
        ours: ourInfo ?? null,
        theirs: theirInfo ?? null,
      });
      // §6.5: merged giữ trạng thái của ours.
      if (ourInfo !== undefined) mergedLayers[key] = ourInfo;
      continue;
    }
    if (result.kind === 'value') mergedLayers[key] = result.value;
  }

  // ---------------------------------------------------------------- object
  const oids = new Set([
    ...Object.keys(baseSnapshot.objects),
    ...Object.keys(oursSnapshot.objects),
    ...Object.keys(theirsSnapshot.objects),
  ]);

  for (const oid of [...oids].sort(compareCodePoints)) {
    const baseObject = baseSnapshot.objects[oid];
    const ourObject = oursSnapshot.objects[oid];
    const theirObject = theirsSnapshot.objects[oid];

    const baseState = baseObject === undefined ? undefined : toState(baseObject);
    const ourState = ourObject === undefined ? undefined : toState(ourObject);
    const theirState = theirObject === undefined ? undefined : toState(theirObject);

    const layerResult = mergeComponent(
      baseState?.layer,
      ourState?.layer,
      theirState?.layer,
      (a, b) => a === b,
    );
    const blobResult = mergeComponent(
      baseState?.blob,
      ourState?.blob,
      theirState?.blob,
      (a, b) => a === b,
    );

    // §6.3.1: cả hai thành phần vắng thì object bị xoá khỏi kết quả.
    const layerAbsent = layerResult.kind === 'absent';
    const blobAbsent = blobResult.kind === 'absent';
    if (layerAbsent && blobAbsent) {
      continue;
    }

    const layerConflict = layerResult.kind === 'conflict';
    const blobConflict = blobResult.kind === 'conflict';

    // §6.3.2: đúng một trong hai thành phần vắng còn thành phần kia có giá trị
    // (ví dụ ours xoá object, theirs sửa blob) là xung đột.
    const halfAbsent = layerAbsent !== blobAbsent;

    let kind: ConflictKind | null = null;
    if (halfAbsent) {
      kind = ourState === undefined ? 'delete-edit' : 'edit-delete';
    } else if (baseState === undefined) {
      // Object chưa tồn tại ở base: một bên thêm, hoặc cả hai bên cùng thêm.
      if (ourState === undefined) {
        kind = null; // chỉ theirs thêm
      } else if (theirState === undefined) {
        kind = null; // chỉ ours thêm
      } else {
        kind = sameState(ourState, theirState) ? null : 'add-add';
      }
    } else if (ourState === undefined) {
      // Ours xoá. Nếu theirs cũng không đổi gì so với base thì đó chỉ là xoá.
      kind = sameState(theirState, baseState) ? null : 'delete-edit';
    } else if (theirState === undefined) {
      kind = sameState(ourState, baseState) ? null : 'edit-delete';
    } else if (blobConflict) {
      kind = 'edit-edit';
    } else if (layerConflict) {
      kind = 'layer-layer';
    }

    if (kind !== null) {
      conflicts.push({
        oid,
        layer: null,
        kind,
        base: baseState ?? null,
        ours: ourState ?? null,
        theirs: theirState ?? null,
      });
      // §6.5: merged giữ trạng thái của ours (kể cả khi ours xoá).
      if (ourState !== undefined) mergedObjects[oid] = ourState;
      continue;
    }

    const layer = layerResult.kind === 'value' ? layerResult.value : undefined;
    const blob = blobResult.kind === 'value' ? blobResult.value : undefined;
    if (layer !== undefined && blob !== undefined) {
      mergedObjects[oid] = { layer, blob };
    }
  }

  // §6.4: object trong kết quả phải tham chiếu tới layer có trong kết quả.
  for (const [oid, state] of Object.entries(mergedObjects)) {
    if (!(state.layer in mergedLayers)) {
      throw invalidSnapshot('object tham chieu toi layer khong co trong ket qua', {
        oid,
        layer: state.layer,
      });
    }
  }

  // §6.5: xung đột của object sắp theo oid; xung đột layer-props đứng cuối,
  // sắp theo KEY.
  const objectConflicts = conflicts.filter((conflict) => conflict.oid !== null);
  const layerConflicts = conflicts.filter((conflict) => conflict.oid === null);
  objectConflicts.sort((a, b) => compareCodePoints(a.oid ?? '', b.oid ?? ''));
  layerConflicts.sort((a, b) => compareCodePoints(a.layer ?? '', b.layer ?? ''));

  return {
    merged: { layers: mergedLayers, objects: mergedObjects },
    conflicts: [...objectConflicts, ...layerConflicts],
  };
}

function toState(object: { layer: string; blob: string }): ObjectState {
  return { layer: object.layer, blob: object.blob };
}

interface EditEdit {
  readonly base: ObjectState;
  readonly ours: ObjectState;
  readonly theirs: ObjectState;
  /** Kết quả §6.2 của thành phần `layer`; `null` nếu chính nó xung đột. */
  readonly layer: string | null;
}

/** Ba trạng thái của một xung đột `edit-edit` và layer gộp; `null` nếu không phải loại này. */
function asEditEdit(conflict: Conflict): EditEdit | null {
  const { base, ours, theirs } = conflict;
  if (conflict.kind !== 'edit-edit' || base === null || ours === null || theirs === null) return null;
  if (!isObjectState(base) || !isObjectState(ours) || !isObjectState(theirs)) return null;
  const layer = mergeComponent(base.layer, ours.layer, theirs.layer, (a, b) => a === b);
  return { base, ours, theirs, layer: layer.kind === 'value' ? layer.value : null };
}

function readEntity(hash: string, readBlob: (hash: string) => string | undefined): BlobEntity {
  const body = readBlob(hash);
  if (body === undefined) {
    throw badObject('missing_reference', 'khong doc duoc blob de gop noi dung', { hash });
  }
  const parsed = storedBlobEntitySchema.safeParse(parseCanonical(body));
  if (!parsed.success) throw badSchema('than blob khong khop schema', { hash });
  return parsed.data;
}

/** Thân của blob gộp; `null` nếu có ít nhất một giá trị xung đột (`spec/protocol.md` §6.10). */
function mergeEntities(base: BlobEntity, ours: BlobEntity, theirs: BlobEntity): string | null {
  if (ours.type !== base.type || theirs.type !== base.type) return null;

  const same = (a: string, b: string): boolean => a === b;
  const color = mergeComponent(base.props.color, ours.props.color, theirs.props.color, same);
  const linetype = mergeComponent(base.props.linetype, ours.props.linetype, theirs.props.linetype, same);
  const lineweight = mergeComponent(
    base.props.lineweight,
    ours.props.lineweight,
    theirs.props.lineweight,
    same,
  );
  if (color.kind !== 'value' || linetype.kind !== 'value' || lineweight.kind !== 'value') return null;

  // `geom` là một giá trị duy nhất: ghép hai nửa có thể ra hình mà không ai vẽ.
  const geomOf = (entity: BlobEntity) => ({ value: entity.geom, text: canonicalize(entity.geom) });
  const geom = mergeComponent(geomOf(base), geomOf(ours), geomOf(theirs), (a, b) => a.text === b.text);
  if (geom.kind !== 'value') return null;

  const merged = {
    geom: geom.value.value,
    props: { color: color.value, linetype: linetype.value, lineweight: lineweight.value },
    type: base.type,
    v: base.v,
  } as BlobEntity;
  // Blob cũ trong kho có thể là polyline 0 đỉnh: không tạo thêm blob như vậy, để người dùng chọn một bên.
  return hasVertices(merged) ? canonicalize(merged) : null;
}

/**
 * Gộp hình dạng và thuộc tính của object sửa ở cả hai bên (`spec/protocol.md` §6.10).
 *
 * Nhận kết quả của `mergeSnapshots`. Hàm thuần: không sửa đầu vào. Người gọi phải
 * ghi `blobs` vào kho **trước khi** tạo cây hay commit. `readBlob` trả `undefined`
 * (không có blob) thì ném lỗi.
 */
export function mergeContents(
  result: MergeResult,
  readBlob: (hash: string) => string | undefined,
): ContentMergeResult {
  const objects: Record<string, ObjectState> = { ...result.merged.objects };
  const conflicts: Conflict[] = [];
  const blobs = new Map<string, string>();

  for (const conflict of result.conflicts) {
    const sides = asEditEdit(conflict);
    if (conflict.oid === null || sides === null || sides.layer === null) {
      conflicts.push(conflict);
      continue;
    }

    const body = mergeEntities(
      readEntity(sides.base.blob, readBlob),
      readEntity(sides.ours.blob, readBlob),
      readEntity(sides.theirs.blob, readBlob),
    );
    if (body === null) {
      conflicts.push(conflict);
      continue;
    }

    const hash = hashObject('blob', body);
    objects[conflict.oid] = { layer: sides.layer, blob: hash };
    if (hash !== sides.base.blob && hash !== sides.ours.blob && hash !== sides.theirs.blob) {
      blobs.set(hash, body);
    }
  }

  return {
    merged: { layers: { ...result.merged.layers }, objects },
    conflicts,
    blobs: [...blobs]
      .map(([hash, body]) => ({ hash, body }))
      .sort((a, b) => compareCodePoints(a.hash, b.hash)),
  };
}

/**
 * Giải một xung đột (`spec/protocol.md` §6.9).
 *
 * Hàm thuần: trả về snapshot **mới**, không sửa snapshot đầu vào.
 *
 * - `keep-ours`: giữ trạng thái của ours (đã có sẵn trong `merged`).
 * - `take-theirs`: thay bằng trạng thái của theirs (có thể là xoá object).
 * - `keep-both`: giữ ours và thêm trạng thái của theirs thành **object mới** với
 *   `oid` mới. Với `delete-edit`/`edit-delete` thì đổi thành giữ phiên bản còn
 *   tồn tại.
 *
 * Với `edit-edit`, lựa chọn chỉ nói về nội dung: thành phần `layer` không xung đột
 * thì mọi bản đều nằm ở layer gộp được, không theo bên được chọn.
 */
export function resolveConflict(
  merged: Snapshot,
  conflict: Conflict,
  choice: ConflictChoice,
  newOid?: string,
): Snapshot {
  const snapshot = validateSnapshot(merged);

  if (conflict.kind === 'layer-props') {
    const key = conflict.layer;
    if (key === null) {
      throw new CoreError('invalid_snapshot', 'xung dot layer phai co KEY', { conflict });
    }
    const layers = { ...snapshot.layers };
    if (choice === 'take-theirs') {
      if (conflict.theirs === null || isObjectState(conflict.theirs)) {
        throw new CoreError('invalid_snapshot', 'khong lay duoc thuoc tinh layer', { conflict });
      }
      layers[key] = conflict.theirs;
    }
    return { layers, objects: { ...snapshot.objects } };
  }

  const oid = conflict.oid;
  if (oid === null) {
    throw new CoreError('invalid_snapshot', 'xung doi object phai co oid', { conflict });
  }

  const objects = { ...snapshot.objects };

  const sides = asEditEdit(conflict);
  if (sides !== null && sides.layer !== null) {
    const { layer, ours, theirs } = sides;
    if (choice === 'keep-both') {
      if (newOid === undefined) {
        throw new CoreError('invalid_snapshot', 'keep-both can co oid moi', { conflict });
      }
      objects[newOid] = { layer, blob: theirs.blob };
    }
    objects[oid] = { layer, blob: choice === 'take-theirs' ? theirs.blob : ours.blob };
    return { layers: { ...snapshot.layers }, objects };
  }

  if (choice === 'keep-ours') {
    return { layers: { ...snapshot.layers }, objects };
  }

  if (choice === 'take-theirs') {
    if (conflict.theirs === null) {
      delete objects[oid];
    } else {
      if (isObjectState(conflict.theirs)) {
        objects[oid] = conflict.theirs;
      } else {
        throw new CoreError('invalid_snapshot', 'khong lay duoc trang thai theirs', { conflict });
      }
    }
    return { layers: { ...snapshot.layers }, objects };
  }

  // keep-both
  if (conflict.kind === 'delete-edit' || conflict.kind === 'edit-delete') {
    // Giữ phiên bản còn tồn tại.
    if (conflict.kind === 'delete-edit' && conflict.theirs !== null && isObjectState(conflict.theirs)) {
      objects[oid] = conflict.theirs;
    }
    return { layers: { ...snapshot.layers }, objects };
  }

  if (newOid === undefined) {
    throw new CoreError('invalid_snapshot', 'keep-both can co oid moi', { conflict });
  }
  if (conflict.theirs === null || !isObjectState(conflict.theirs)) {
    throw new CoreError('invalid_snapshot', 'khong co trang thai theirs de giu ca hai ben', { conflict });
  }
  objects[newOid] = conflict.theirs;

  return { layers: { ...snapshot.layers }, objects };
}
