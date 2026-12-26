/**
 * Bảng màu ACI: dữ liệu nằm ở `core-ts/src/aciPalette.ts`, dùng chung với bộ vẽ
 * ô ảnh của server. Nhập thẳng tệp nguồn, không qua gói `@cadgit/core`,
 * vì gói đó kéo theo `node:crypto`.
 */
export * from '../../../core-ts/src/aciPalette';
