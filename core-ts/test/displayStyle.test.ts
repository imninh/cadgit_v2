import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

import { describe, expect, it } from 'vitest';

import {
  DARK_BACKGROUND,
  LIGHT_BACKGROUND,
  MIN_CONTRAST,
  aciToCss,
  contrastRatio,
  displayColor,
  linetypeToDash,
  lineweightToWidth,
  resolveLinetype,
  specColor,
} from '../src/index.js';

const LIGHT = { dark: false, background: LIGHT_BACKGROUND };
const DARK = { dark: true, background: DARK_BACKGROUND };

describe('màu và nét hiển thị dùng chung', () => {
  it('ACI 7 đổi theo nền', () => {
    expect(displayColor('aci:7', 'A', LIGHT)).toBe('#000000');
    expect(displayColor('aci:7', 'A', DARK)).toBe('#FFFFFF');
  });

  it('mọi màu ACI đều đọc được trên cả hai nền', () => {
    for (let index = 1; index <= 255; index += 1) {
      expect(aciToCss(index)).toMatch(/^#[0-9A-F]{6}$/);
      for (const surface of [LIGHT, DARK]) {
        expect(contrastRatio(displayColor(`aci:${index}`, 'A', surface), surface.background)).toBeGreaterThanOrEqual(MIN_CONTRAST);
      }
    }
  });

  it('spec sai thì không có màu; layer không màu lấy màu ổn định theo khóa', () => {
    for (const raw of ['aci:0', 'aci:256', 'aci:x', 'rgb:1,2', 'rgb:1,2,300', 'bylayer', undefined, 7]) {
      expect(specColor(raw)).toBeNull();
    }
    expect(specColor('rgb:1,2,255')).toBe('#0102FF');
    expect(displayColor('bylayer', 'NHA', LIGHT)).toBe(displayColor(undefined, 'NHA', LIGHT));
  });

  it('kiểu nét và độ dày', () => {
    expect(linetypeToDash(resolveLinetype('bylayer', 'HIDDEN'))).toEqual([8, 5]);
    expect(linetypeToDash('kieu-la')).toBeUndefined();
    expect([undefined, 'default', 'lw:0', 'lw:50', 'lw:9999'].map(lineweightToWidth)).toEqual([2, 2, 1, 2, 5]);
  });

  it('web nhập thẳng mã nguồn, nên tệp dùng chung không được kéo theo module khác', () => {
    for (const [name, allowed] of [['displayStyle', ['./aciPalette.js']], ['aciPalette', []]] as const) {
      const source = readFileSync(fileURLToPath(new URL(`../src/${name}.ts`, import.meta.url)), 'utf8');
      const imports = [...source.matchAll(/^(?:import|export)\b.*\bfrom '([^']+)'/gm)].map((match) => match[1]);
      expect(imports).toEqual(allowed);
    }
  });
});
