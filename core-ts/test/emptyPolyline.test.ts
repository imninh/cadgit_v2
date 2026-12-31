/** Polyline 0 đỉnh: từ chối khi ghi mới, vẫn đọc được blob cũ trong kho (`spec/format.md` §6). */

import { describe, expect, it } from 'vitest';

import {
  blobEntitySchema,
  blobTextDisplay,
  blobToEntity,
  blobToFeature,
  entityToBlob,
  hashObject,
  mergeContents,
  mergeSnapshots,
  type MergeResult,
  type Snapshot,
} from '../src/index.js';

const PROPS = { color: 'bylayer', linetype: 'bylayer', lineweight: 'bylayer' };
const TYPES = ['LWPolyline', 'Polyline2d', 'Polyline3d'] as const;
const BAD_SCHEMA = expect.objectContaining({
  code: 'bad_object',
  details: expect.objectContaining({ reason: 'bad_schema' }),
}) as Error;

/** Thân canonical của một polyline, viết thẳng như kho đang giữ. */
const bodyOf = (type: string, vertices: string, color = 'bylayer', lineweight = 'bylayer'): string =>
  `{"geom":{"vertices":${vertices}},"props":{"color":"${color}","linetype":"bylayer","lineweight":"${lineweight}"},"type":"${type}","v":1}`;

const block = (type: string, vertices: unknown): unknown => ({
  type: 'BlockReference',
  geom: { name: 'cay', position: [0, 0, 0], rotation: 0, parts: [[type, '0', { vertices }, PROPS]] },
  props: PROPS,
});

describe('polyline 0 đỉnh', () => {
  it.each(TYPES)('%s: từ chối khi ghi, đứng riêng hay trong khối', (type) => {
    expect(() => entityToBlob({ type, geom: { vertices: [] }, props: PROPS } as never)).toThrow(BAD_SCHEMA);
    expect(() => entityToBlob(block(type, []) as never)).toThrow(BAD_SCHEMA);
    expect(() => blobToEntity(bodyOf(type, '[]'))).toThrow(BAD_SCHEMA);
    const parsed = blobEntitySchema.safeParse(JSON.parse(bodyOf(type, '[]')));
    expect(parsed.error?.issues.map((issue) => issue.path)).toEqual([['geom', 'vertices']]);
  });

  it('một đỉnh vẫn hợp lệ', () => {
    expect(() => entityToBlob({ type: 'Polyline3d', geom: { vertices: [[1, 2, 3]] }, props: PROPS })).not.toThrow();
    expect(() => entityToBlob(block('Polyline3d', [[1, 2, 3]]) as never)).not.toThrow();
  });

  it.each(TYPES)('%s cũ trong kho vẫn đọc được để hiển thị', (type) => {
    expect(blobToFeature('o', 'A', bodyOf(type, '[]'))?.properties.type).toBe(type);
    expect(blobTextDisplay(bodyOf(type, '[]'))).toBeNull();
  });

  describe('gộp nội dung (spec/protocol.md §6.10)', () => {
    const OID = '3f2a9c10-7b1e-4d2a-9c55-0a1b2c3d4e5f';
    const merge = (base: string, ours: string, theirs: string) => {
      const bodies = new Map([base, ours, theirs].map((body) => [hashObject('blob', body), body]));
      const snapshot = (body: string): Snapshot => ({
        layers: { A: { name: 'A', props: { color: 'aci:7', linetype: 'continuous', lineweight: 'default' } } },
        objects: { [OID]: { layer: 'A', blob: hashObject('blob', body) } },
      });
      const result: MergeResult = mergeSnapshots(snapshot(base), snapshot(ours), snapshot(theirs));
      return mergeContents(result, (hash) => bodies.get(hash));
    };
    const empty = (color: string, lineweight: string) => bodyOf('LWPolyline', '[]', color, lineweight);

    it('không ném lỗi, cũng không tạo thêm blob 0 đỉnh: giữ xung đột', () => {
      const merged = merge(empty('bylayer', 'bylayer'), empty('aci:1', 'bylayer'), empty('bylayer', 'lw:50'));
      expect(merged.conflicts).toHaveLength(1);
      expect(merged.blobs).toEqual([]);
    });

    it('một bên đã sửa thành polyline có đỉnh thì gộp như thường', () => {
      const fixed = '[[0,0,0,0,0],[5000000,0,0,0,0]]';
      const merged = merge(empty('bylayer', 'bylayer'), empty('aci:1', 'bylayer'), bodyOf('LWPolyline', fixed));
      expect(merged.conflicts).toEqual([]);
      expect(merged.blobs.map((blob) => blob.body)).toEqual([bodyOf('LWPolyline', fixed, 'aci:1')]);
    });
  });
});
