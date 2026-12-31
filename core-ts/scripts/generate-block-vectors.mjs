/**
 * Sinh vector của `BlockReference` (`spec/format.md` §6.1 và §11):
 * `canonical/block-entities.json`, `canonical/block-rejects.json`, `merge-content/block.json`.
 *
 * Chạy: `npm run vectors:block`. Script tự kiểm tra trước khi ghi: vòng kín, thứ tự phần,
 * mã lỗi của từng ca bị từ chối, và kết quả gộp viết tay của từng ca merge.
 */

import { writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

import {
  blobToEntity,
  canonicalize,
  entityToBlob,
  MAX_BLOCK_PARTS,
  mergeContents,
  mergeSnapshots,
} from '../dist/index.js';

const vectorDir = join(dirname(dirname(dirname(fileURLToPath(import.meta.url)))), 'spec', 'vectors');

const PROPS = { color: 'bylayer', linetype: 'bylayer', lineweight: 'bylayer' };
const line = (x, layer = '0') => ['Line', layer, { start: [0, 0, 0], end: [x, 0, 0] }, PROPS];
const point = (x = 0) => ['Point', '0', { position: [x, 0, 0] }, PROPS];
const circle = (radius = 0.5) => ['Circle', '0', { center: [0, 0, 0], radius }, PROPS];

const block = (geom, props = PROPS) => ({
  type: 'BlockReference',
  geom: { name: 'cay', position: [10, 20, 0], rotation: 0, parts: [circle()], ...geom },
  props,
});

/** Một phần cho mỗi kiểu đơn. */
const PART_OF = {
  Line: line(1),
  Point: point(1),
  Circle: circle(),
  Arc: ['Arc', '0', { center: [0, 0, 0], radius: 1, startAngle: -Math.PI / 2, endAngle: Math.PI }, PROPS],
  Ellipse: ['Ellipse', '0', { center: [0, 0, 0], majorAxis: [2, 0, 0], radiusRatio: 0.5, startParam: 0, endParam: 2 * Math.PI }, PROPS],
  LWPolyline: ['LWPolyline', '0', { vertices: [[0, 0, 0, 0, 0], [2, 0, 1, 0.1, 0.1], [2, 1, 0, 0, 0]], closed: true, elevation: 0 }, PROPS],
  Polyline2d: ['Polyline2d', '0', { vertices: [[0, 0, 0.5], [2, 0, 0]], elevation: 1.5 }, PROPS],
  Polyline3d: ['Polyline3d', '0', { vertices: [[0, 0, 0], [1, 1, 1]], closed: false }, PROPS],
  Text: ['Text', '0', { position: [0, 0, 0], height: 2.5, rotation: 0, contents: 'Cây số 1', style: 'Standard', widthFactor: 1, hAlign: 1, alignPoint: [1, 0, 0] }, PROPS],
  MText: ['MText', '0', { location: [0, 0, 0], height: 2.5, rotation: 0, contents: 'Cây\\Psố 1', style: 'Standard', width: 0, attachment: 5 }, PROPS],
};

// ---------------------------------------------------------------- block-entities
const MIXED = [
  line(5, 'Nét'),
  circle(),
  ['Text', 'CHỮ', { position: [0, 1, 0], height: 1, rotation: 0, contents: 'B', style: 'standard' }, { color: 'byblock', linetype: 'ByBlock', lineweight: 'byblock' }],
  point(2),
];

const ENTITY_CASES = [
  ...Object.entries(PART_OF).map(([type, part]) => [`block-part-${type.toLowerCase()}`, block({ parts: [part] })]),
  ['block-all-types', block({ parts: Object.values(PART_OF) }, { color: 'aci:3', linetype: 'Dashed', lineweight: 'lw:25' })],
  ['block-defaults-written', block({ scale: [1, 1, 1], base: [0, 0, 0], normal: [0, 0, 1] })],
  ['block-defaults-omitted', block({})],
  ['block-scale-almost-one', block({ scale: [1.0000000001, 1, 1] })],
  ['block-negative-nonuniform-scale', block({ rotation: Math.PI / 6, scale: [-2, 0.5, 1] })],
  ['block-tilted-normal', block({ position: [1, 2, 3], rotation: -Math.PI / 2, normal: [0, 0.6, 0.8] })],
  ['block-base-not-zero', block({ base: [100.5, -200.25, 3], parts: [['Line', '0', { start: [100.5, -200.25, 3], end: [101.5, -200.25, 3] }, PROPS]] })],
  ['block-duplicate-parts', block({ parts: [line(1), circle(), line(1)] })],
  ['block-parts-order-1', block({ parts: MIXED })],
  ['block-parts-order-2', block({ parts: [...MIXED].reverse() })],
  // So theo điểm mã: U+FF21 đứng trước U+1F333; so theo đơn vị UTF-16 thì ngược lại.
  ['block-parts-code-point-order', block({ parts: [line(1, '\u{1F333}'), line(1, '\uFF21'), line(1, 'Z')] })],
  // Số không sắp theo giá trị: "10000000" đứng trước "9000000".
  ['block-parts-sorted-as-text', block({ parts: [line(9), line(10), line(-1)] })],
  ['block-vietnamese-name-and-layer', block({ name: 'Cây Xanh Đô Thị', parts: [line(1, 'Cây xanh')] })],
  ['block-vietnamese-decomposed', block({ name: 'Cây Xanh Đô Thị'.normalize('NFD'), parts: [line(1, 'Cây xanh'.normalize('NFD'))] })],
  ['block-mixed-case-name', block({ name: 'CaY-01 $CG1234567' })],
  ['block-name-244-characters', block({ name: 'n'.repeat(244) })],
  ['block-text-with-props-marker', block({ parts: [['Text', '0', { position: [0, 0, 0], height: 1, rotation: 0, contents: 'a,"props":{"color":"x"}', style: 'standard' }, PROPS]] })],
  ['block-part-props-defaulted', block({ parts: [['Point', '0', { position: [0, 0, 0] }, {}]] })],
];

const entities = ENTITY_CASES.map(([name, input]) => {
  const { body, hash } = entityToBlob(input);
  const again = entityToBlob(blobToEntity(body));
  if (again.body !== body || again.hash !== hash) throw new Error(`ca "${name}": vong kin khong khop`);
  if (body.split(',"props":').length !== 2) throw new Error(`ca "${name}": ,"props": phai co dung mot lan`);
  return { name, in: input, body, hash };
});

const byName = new Map(entities.map((item) => [item.name, item]));
for (const [a, b] of [
  ['block-defaults-written', 'block-defaults-omitted'],
  ['block-scale-almost-one', 'block-defaults-omitted'],
  ['block-parts-order-1', 'block-parts-order-2'],
  ['block-vietnamese-name-and-layer', 'block-vietnamese-decomposed'],
]) {
  if (byName.get(a).hash !== byName.get(b).hash) throw new Error(`"${a}" va "${b}" phai cung ma bam`);
}

// ---------------------------------------------------------------- block-rejects
const Q_PROPS = PROPS;
const qPoint = (x) => ['Point', '0', { position: [x, 0, 0] }, Q_PROPS];
const body = (geom, extra = {}) =>
  canonicalize({
    type: 'BlockReference',
    geom: { name: 'cay', position: [0, 0, 0], rotation: 0, parts: [qPoint(1)], ...geom },
    props: Q_PROPS,
    v: 1,
    ...extra,
  });
const nested = ['BlockReference', '0', { name: 'con', position: [0, 0, 0], rotation: 0, parts: [qPoint(1)] }, Q_PROPS];
const compactPoint = ['Point', '0', { position: [0, 0, 0] }, {}];
const without = (value, key) => Object.fromEntries(Object.entries(value).filter(([name]) => name !== key));

const REJECT_CASES = [
  ['empty-parts', { in: block({ parts: [] }) }, 'bad_object'],
  ['missing-parts', { in: { ...block({}), geom: without(block({}).geom, 'parts') } }, 'bad_object'],
  ['missing-rotation', { in: { ...block({}), geom: without(block({}).geom, 'rotation') } }, 'bad_object'],
  ['too-many-parts', { in: block({ parts: Array(MAX_BLOCK_PARTS + 1).fill(compactPoint) }) }, 'entity_too_large'],
  ['nested-block', { in: block({ parts: [['BlockReference', '0', block({}).geom, PROPS]] }) }, 'bad_object'],
  ['unsupported-part-type', { in: block({ parts: [['Hatch', '0', {}, PROPS]] }) }, 'bad_object'],
  ['part-as-object', { in: block({ parts: [{ type: 'Point', layer: '0', geom: { position: [0, 0, 0] }, props: PROPS }] }) }, 'bad_object'],
  ['part-with-three-elements', { in: block({ parts: [point().slice(0, 3)] }) }, 'bad_object'],
  ['part-with-five-elements', { in: block({ parts: [[...point(), 1]] }) }, 'bad_object'],
  ['part-bad-geometry', { in: block({ parts: [circle(0)] }) }, 'bad_object'],
  ['part-coordinate-null', { in: block({ parts: [point(null)] }) }, 'bad_object'],
  ['part-coordinate-out-of-range', { in: block({ parts: [point(1e10)] }) }, 'number_out_of_range'],
  ['part-bad-color', { in: block({ parts: [[...point().slice(0, 3), { ...PROPS, color: 'aci:0' }]] }) }, 'bad_object'],
  ['part-bad-layer', { in: block({ parts: [line(1, 'a/b')] }) }, 'bad_object'],
  ['part-empty-layer', { in: block({ parts: [line(1, '')] }) }, 'bad_object'],
  ['zero-scale', { in: block({ scale: [1, 0, 1] }) }, 'bad_object'],
  ['scale-rounds-to-zero', { in: block({ scale: [1, 1, 1e-10] }) }, 'bad_object'],
  ['empty-name', { in: block({ name: '' }) }, 'bad_object'],
  ['anonymous-name', { in: block({ name: '*U12' }) }, 'bad_object'],
  ['name-with-forbidden-character', { in: block({ name: 'cay|xanh' }) }, 'bad_object'],
  ['name-with-control-character', { in: block({ name: 'cay\u0007' }) }, 'bad_object'],
  ['name-245-characters', { in: block({ name: 'n'.repeat(245) }) }, 'bad_object'],
  ['name-with-reserved-suffix', { in: block({ name: 'Cay$cg0123abcd' }) }, 'bad_object'],
  // Gấp chữ xong mới thành đuôi dành riêng: vẫn không ghi được.
  ['name-folds-to-reserved-suffix', { in: block({ name: 'Cay$CG0123ABCD' }) }, 'bad_object'],
  ['name-with-lone-surrogate', { in: block({ name: 'cay\ud800' }) }, 'not_canonical'],
  ['body-empty-parts', { body: body({ parts: [] }) }, 'bad_object'],
  ['body-too-many-parts', { body: body({ parts: Array(MAX_BLOCK_PARTS + 1).fill(qPoint(0)) }) }, 'bad_object'],
  ['body-nested-block', { body: body({ parts: [nested] }) }, 'bad_object'],
  ['body-zero-scale', { body: body({ scale: [1000000000, 0, 1000000000] }) }, 'bad_object'],
  ['body-default-scale-written', { body: body({ scale: [1000000000, 1000000000, 1000000000] }) }, 'bad_object'],
  ['body-default-base-written', { body: body({ base: [0, 0, 0] }) }, 'bad_object'],
  ['body-default-normal-written', { body: body({ normal: [0, 0, 1000000000] }) }, 'bad_object'],
  ['body-part-default-written', { body: body({ parts: [['Circle', '0', { center: [0, 0, 0], normal: [0, 0, 1000000000], radius: 1 }, Q_PROPS]] }) }, 'bad_object'],
  ['body-unfolded-name', { body: body({ name: 'Cay' }) }, 'bad_object'],
  ['body-name-with-reserved-suffix', { body: body({ name: 'cay$cg0123abcd' }) }, 'bad_object'],
  ['body-unsorted-parts', { body: body({ parts: [qPoint(2), qPoint(1)] }) }, 'bad_object'],
  ['body-unfolded-part-layer', { body: body({ parts: [['Point', 'nha', { position: [1, 0, 0] }, Q_PROPS]] }) }, 'bad_object'],
  ['body-extra-geom-key', { body: body({ xscale: 1 }) }, 'bad_object'],
  ['body-extra-key-in-part-geom', { body: body({ parts: [['Point', '0', { position: [1, 0, 0], z: 1 }, Q_PROPS]] }) }, 'bad_object'],
  ['body-part-props-missing-field', { body: body({ parts: [['Point', '0', { position: [1, 0, 0] }, { color: 'bylayer' }]] }) }, 'bad_object'],
  ['body-part-bad-geometry', { body: body({ parts: [['Circle', '0', { center: [0, 0, 0], radius: 0 }, Q_PROPS]] }) }, 'bad_object'],
  ['body-scale-not-integer', { body: body({}).replace('"rotation":0', '"rotation":0,"scale":[0.5,1,1]') }, 'not_canonical'],
];

const rejects = REJECT_CASES.map(([name, input, error]) => {
  let code = null;
  try {
    if ('body' in input) blobToEntity(input.body);
    else entityToBlob(input.in);
  } catch (thrown) {
    code = thrown.code ?? String(thrown);
  }
  if (code !== error) throw new Error(`ca "${name}": mong ${error} nhung nhan ${code}`);
  return { name, ...input, error };
});

// ---------------------------------------------------------------- merge-content/block
const LAYERS = { A: { name: 'A', props: { color: 'aci:7', linetype: 'continuous', lineweight: 'default' } } };
const OID = '00000001-7b1e-4d2a-9c55-0a1b2c3d4e5f';
const BASE = { geom: {}, props: {} };
const RED = { color: 'aci:1' };
const MOVED = { position: [30, 40, 0] };
const EDITED = { parts: [circle(), line(3)] };

/** [tên, ours, theirs, gộp mong đợi hoặc null nếu là xung đột]. Mỗi bên là phần khác với gốc. */
const MERGE_CASES = [
  ['placement-vs-props', { geom: MOVED }, { props: RED }, { geom: MOVED, props: RED }],
  ['props-vs-content', { props: RED }, { geom: EDITED }, { geom: EDITED, props: RED }],
  ['content-vs-placement', { geom: EDITED }, { geom: MOVED }, null],
  ['placement-vs-placement', { geom: MOVED }, { geom: { rotation: 1 } }, null],
  ['content-vs-content', { geom: EDITED }, { geom: { parts: [line(3)] } }, null],
  ['rename-vs-content', { geom: { name: 'cay moi' } }, { geom: EDITED }, null],
  ['same-edit-both-sides', { geom: EDITED }, { geom: EDITED }, { geom: EDITED }],
  ['same-content-and-one-color', { geom: EDITED }, { geom: { parts: [line(3), circle()] }, props: RED }, { geom: EDITED, props: RED }],
  ['props-on-both-sides', { props: RED }, { props: { lineweight: 'lw:50' } }, { props: { ...RED, lineweight: 'lw:50' } }],
  ['same-prop-on-both-sides', { props: RED }, { props: { color: 'aci:2' } }, null],
];

const blobOf = ({ geom = {}, props = {} }) => entityToBlob(block(geom, { ...PROPS, ...props }));
const snapshotOf = (blob) => ({ layers: LAYERS, objects: { [OID]: { layer: 'A', blob: blob.hash } } });

const merges = MERGE_CASES.map(([name, oursEdit, theirsEdit, mergedEdit]) => {
  const blobs = [BASE, oursEdit, theirsEdit].map(blobOf);
  const bodies = Object.fromEntries(
    blobs.map((blob) => [blob.hash, blob.body]).sort(([a], [b]) => (a < b ? -1 : 1)),
  );
  const [base, ours, theirs] = blobs.map(snapshotOf);
  const expected = mergeContents(mergeSnapshots(base, ours, theirs), (hash) => bodies[hash]);
  const wanted = mergedEdit === null ? blobs[1] : blobOf(mergedEdit);
  if (expected.conflicts.length !== (mergedEdit === null ? 1 : 0) || expected.merged.objects[OID].blob !== wanted.hash) {
    throw new Error(`ca merge "${name}" khong dung ket qua viet tay`);
  }
  return { name, bodies, base, ours, theirs, expected };
});

// ---------------------------------------------------------------- ghi file
function write(path, text, count) {
  writeFileSync(join(vectorDir, path), text, { encoding: 'utf8' });
  console.log(`${path}: ${count} ca`);
}

write('canonical/block-entities.json', `${JSON.stringify(entities, null, 2)}\n`, entities.length);
// Mỗi ca một dòng: hai ca 2.001 phần mà xuống dòng thì tệp hơn 1 MB.
write('canonical/block-rejects.json', `[\n${rejects.map((item) => `  ${JSON.stringify(item)}`).join(',\n')}\n]\n`, rejects.length);
write('merge-content/block.json', `${JSON.stringify(merges, null, 2)}\n`, merges.length);
