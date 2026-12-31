import { describe, expect, it } from 'vitest';

import { entityToBlob } from '../src/convert.js';
import { blobToFeature } from '../src/geometry.js';
import { blobTextDisplay, plainMText, plainText } from '../src/textDisplay.js';

const PROPS = { color: 'bylayer', linetype: 'bylayer', lineweight: 'bylayer' };

function blobOf(type: 'Text' | 'MText', geom: Record<string, unknown>): string {
  const place = type === 'Text' ? { position: [1, 2, 0] } : { location: [1, 2, 0] };
  return entityToBlob({
    type,
    geom: { ...place, height: 2.5, rotation: 0, contents: 'Nhà', style: 'Standard', ...geom },
    props: PROPS,
  } as never).body;
}

describe('nội dung MText', () => {
  it.each([
    ['Dòng 1\\PDòng 2', 'Dòng 1\nDòng 2'],
    ['{\\fArial|b0|i0|c163|p34;Nhà văn hóa}', 'Nhà văn hóa'],
    ['\\A1;\\H2.5x;\\C1;Đỏ \\c255;thật', 'Đỏ thật'],
    ['\\pxqc,i-3,l3;Giữa', 'Giữa'],
    ['\\W0.8;\\Q15;\\T1.2;Hẹp', 'Hẹp'],
    ['\\LGạch\\l \\Otrên\\o \\Kngang\\k', 'Gạch trên ngang'],
    ['a\\~b', 'a b'],
    ['C:\\\\bản vẽ \\{1\\}', 'C:\\bản vẽ {1}'],
    // Dấu \ đã thoát thì phần sau là chữ, không phải mã.
    ['\\\\Pháp \\\\U+0041', '\\Pháp \\U+0041'],
    ['\\S1/2; \\S+0.1^-0.2; \\S3#4;', '1/2 +0.1/-0.2 3/4'],
    ['m\\S2^ ;', 'm2'],
    ['\\U+0110\\U+00E0 \\M+1826F', 'Đà '],
    ['%%c20 %%p5 45%%d 100%%%', 'Ø20 ±5 45° 100%'],
    ['a^Jb^Ic^ d', 'a\nb c^d'],
    ['a\r\nb', 'a\nb'],
    // Mã lạ hoặc thiếu dấu `;`: bỏ mã, giữ chữ.
    ['\\yLạ \\Hchữ còn nguyên', 'Lạ chữ còn nguyên'],
    ['cuối\\', 'cuối'],
    ['{{\\C1;lồng}} nhau', 'lồng nhau'],
    ['', ''],
  ])('%j thành %j', (contents, expected) => {
    expect(plainMText(contents)).toBe(expected);
  });
});

describe('nội dung Text', () => {
  it.each([
    ['%%uTiêu đề%%u', 'Tiêu đề'],
    ['%%C20 %%176', 'Ø20 °'],
    ['\\U+00D8100', 'Ø100'],
    // Text không có mã định dạng của MText: giữ nguyên.
    ['A\\P{B}', 'A\\P{B}'],
    ['a\u0000\tb\nc', 'a b c'],
  ])('%j thành %j', (contents, expected) => {
    expect(plainText(contents)).toBe(expected);
  });
});

describe('chiều cao, góc, điểm neo', () => {
  it('đổi q6 thành đơn vị bản vẽ, ang thành độ', () => {
    expect(blobTextDisplay(blobOf('Text', { rotation: Math.PI / 2 }))).toEqual({ text: 'Nhà', height: 2.5, rotation: 90 });
    expect(blobTextDisplay(blobOf('Text', { rotation: -Math.PI / 6, height: 0.3 }))).toEqual({
      text: 'Nhà',
      height: 0.3,
      rotation: 330,
    });
  });

  it.each([
    [{}, undefined],
    [{ hAlign: 1 }, 'center-baseline'],
    [{ hAlign: 2 }, 'right-baseline'],
    [{ hAlign: 4 }, 'center-middle'],
    [{ vAlign: 1 }, 'left-bottom'],
    [{ hAlign: 1, vAlign: 2 }, 'center-middle'],
    [{ hAlign: 2, vAlign: 3 }, 'right-top'],
    [{ hAlign: 3 }, undefined],
    [{ hAlign: 5 }, undefined],
  ])('Text %j neo ở %s, khớp với điểm của hình', (align, anchor) => {
    const aligned = Object.keys(align).length > 0;
    const body = blobOf('Text', { ...align, ...(aligned ? { alignPoint: [30, 40, 0] } : {}) });
    const display = blobTextDisplay(body);
    expect(display?.anchor).toBe(anchor);
    const feature = blobToFeature('o', 'A', body);
    // Neo khác mặc định thì điểm là alignPoint; mặc định (kể cả Aligned, Fit) thì là position.
    expect(feature?.geometry).toEqual({ type: 'Point', coordinates: anchor === undefined ? [1, 2] : [30, 40] });
    expect(feature?.properties).toMatchObject({ ...display });
  });

  it('MText: chín kiểu attachment, mặc định là góc trên trái', () => {
    const anchors = [undefined, 2, 3, 4, 5, 6, 7, 8, 9].map(
      (attachment) => blobTextDisplay(blobOf('MText', attachment === undefined ? {} : { attachment }))?.anchor,
    );
    expect(anchors).toEqual([
      ...['left-top', 'center-top', 'right-top'],
      ...['left-middle', 'center-middle', 'right-middle'],
      ...['left-bottom', 'center-bottom', 'right-bottom'],
    ]);
  });

  it('kiểu khác trả null', () => {
    const line = entityToBlob({ type: 'Line', geom: { start: [0, 0, 0], end: [1, 1, 0] }, props: PROPS } as never).body;
    expect(blobTextDisplay(line)).toBeNull();
  });
});
