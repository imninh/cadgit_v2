import { describe, expect, it } from 'vitest';

import {
  CoreError,
  entityToBlob,
  mergeContents,
  mergeSnapshots,
  type Conflict,
  type MergeResult,
  type Snapshot,
  type WtEntityInput,
} from '../src/index.js';

const LAYER = { name: 'A', props: { color: 'aci:7', linetype: 'continuous', lineweight: 'default' } };
const OID_1 = '3f2a9c10-7b1e-4d2a-9c55-0a1b2c3d4e5f';
const OID_2 = 'bf2a9c10-7b1e-4d2a-9c55-0a1b2c3d4e5f';

function line(x: number, color: string): { hash: string; body: string } {
  const entity: WtEntityInput = {
    type: 'Line',
    geom: { start: [0, 0, 0], end: [x, 0, 0] },
    props: { color, linetype: 'bylayer', lineweight: 'bylayer' },
  };
  return entityToBlob(entity);
}

const BASE = line(10, 'bylayer');
const RED = line(10, 'aci:1');
const LONG = line(20, 'bylayer');
const LONGER = line(30, 'bylayer');
const RED_LONG = line(20, 'aci:1');

const BODIES = new Map([BASE, RED, LONG, LONGER].map((blob) => [blob.hash, blob.body]));
const read = (hash: string): string | undefined => BODIES.get(hash);

function snapshot(blobs: Record<string, { hash: string }>): Snapshot {
  return {
    layers: { A: LAYER },
    objects: Object.fromEntries(
      Object.entries(blobs).map(([oid, blob]) => [oid, { layer: 'A', blob: blob.hash }]),
    ),
  };
}

function deepFreeze<T>(value: T): T {
  if (typeof value === 'object' && value !== null) {
    for (const item of Object.values(value)) deepFreeze(item);
    Object.freeze(value);
  }
  return value;
}

/** `OID_1` gộp được, `OID_2` hai bên cùng đổi hình. */
function mixed(): MergeResult {
  return mergeSnapshots(
    snapshot({ [OID_1]: BASE, [OID_2]: BASE }),
    snapshot({ [OID_1]: RED, [OID_2]: LONG }),
    snapshot({ [OID_1]: LONG, [OID_2]: LONGER }),
  );
}

describe('mergeContents (spec/protocol.md §6.10)', () => {
  it('gop object gop duoc, giu nguyen xung dot that', () => {
    const input = mixed();
    const result = mergeContents(input, read);
    expect(result.merged.objects[OID_1]).toEqual({ layer: 'A', blob: RED_LONG.hash });
    expect(result.merged.objects[OID_2]).toEqual({ layer: 'A', blob: LONG.hash });
    expect(result.conflicts).toEqual([input.conflicts[1]]);
    expect(result.blobs).toEqual([RED_LONG]);
  });

  it('khong sua dau vao', () => {
    const input = deepFreeze(mixed());
    const before = JSON.stringify(input);
    const result = mergeContents(input, read);
    expect(JSON.stringify(input)).toBe(before);
    expect(result.merged.objects).not.toBe(input.merged.objects);
  });

  it.each([
    ['base', BASE],
    ['ours', RED],
    ['theirs', LONG],
  ])('thieu blob cua %s thi nem loi, khong coi la xung dot', (_side, missing) => {
    const input = mixed();
    const run = (): unknown =>
      mergeContents(input, (hash) => (hash === missing.hash ? undefined : read(hash)));
    expect(run).toThrow(CoreError);
    expect(run).toThrow(
      expect.objectContaining({ code: 'bad_object', details: { reason: 'missing_reference', hash: missing.hash } }),
    );
  });

  it('than blob sai schema thi nem loi', () => {
    expect(() => mergeContents(mixed(), () => '{"v":1}')).toThrow(CoreError);
  });

  it('khong co xung dot can xet thi khong doc blob nao', () => {
    const calls: string[] = [];
    const reader = (hash: string): string | undefined => {
      calls.push(hash);
      return undefined;
    };
    const deleted = mergeSnapshots(
      snapshot({ [OID_1]: BASE }),
      snapshot({}),
      snapshot({ [OID_1]: RED }),
    );
    expect(deleted.conflicts[0]?.kind).toBe('delete-edit');
    expect(mergeContents(deleted, reader)).toEqual({ ...deleted, blobs: [] });
    expect(calls).toEqual([]);
  });

  it('edit-edit thieu base (du lieu cu) thi giu nguyen xung dot', () => {
    const input = mixed();
    const first = input.conflicts[0] as Conflict;
    const broken: MergeResult = { merged: input.merged, conflicts: [{ ...first, base: null }] };
    expect(mergeContents(broken, read)).toEqual({ ...broken, blobs: [] });
  });
});
