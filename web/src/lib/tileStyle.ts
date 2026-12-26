import {Fill, Stroke, Style} from 'ol/style';

import {
  POLYGON_FILL_ALPHA,
  hasOwnColor,
  lineweightToWidth,
  linetypeToDash,
  resolveLinetype,
} from '../../../core-ts/src/displayStyle';
import {layerOpacity, type DisplaySettings} from './displaySettings';
import {pointDot} from './featureStyle';
import {layerDisplayColor, type LayerColorOptions} from './layerColor';
import {withAlpha} from './tileMode';

export {DEFAULT_STROKE_WIDTH, lineweightToWidth} from '../../../core-ts/src/displayStyle';

/** Thuộc tính của một feature trong ô MVT (spec: có thêm ba thuộc tính khi không bylayer). */
export interface TileFeatureProps {
  readonly layer: string;
  readonly color?: unknown;
  readonly linetype?: unknown;
  readonly lineweight?: unknown;
}

export interface TileStyleInput {
  readonly props: TileFeatureProps;
  readonly polygon: boolean;
  /** Màu layer đã qua tùy chỉnh của người xem. */
  readonly layerColor: string;
  /** Màu layer có do người xem chọn riêng (tùy chỉnh hiển thị) không. */
  readonly layerColorCustomized: boolean;
  /** Linetype của layer. */
  readonly layerLinetype: string;
  readonly display: DisplaySettings;
  readonly color: LayerColorOptions;
  readonly zIndex: number;
}

/**
 * Màu nét của một object. Thứ tự ưu tiên, giống chế độ thường:
 * 1. người xem đã chọn màu cho layer: dùng màu đó cho mọi object của layer;
 * 2. object có màu riêng `aci:N` hoặc `rgb:R,G,B`: dùng màu đó (qua kiểm tra
 *    tương phản với nền như màu layer);
 * 3. còn lại (không có thuộc tính, `byblock`, giá trị lạ): màu layer.
 */
export function tileObjectColor(input: Pick<TileStyleInput, 'props' | 'layerColor' | 'layerColorCustomized' | 'color'>): string {
  if (input.layerColorCustomized) return input.layerColor;
  const own = input.props.color;
  if (hasOwnColor(own)) {
    return layerDisplayColor({key: input.props.layer, props: {color: own}}, input.color);
  }
  return input.layerColor;
}

/** Nền của mọi vùng kín nằm dưới nét của mọi label; giữa các nền thì theo thứ tự trong ô (lớn trước, nhỏ sau). */
const FILL_Z_INDEX = -1;

/** Style của một object trong ô vector: màu, kiểu nét, độ dày riêng khi có; độ đục theo layer. */
export function tileFeatureStyle(input: TileStyleInput): Style[] {
  const color = tileObjectColor(input);
  const opacity = layerOpacity(input.display, input.props.layer);
  const linetype = typeof input.props.linetype === 'string' ? input.props.linetype : 'bylayer';
  const lineweight = typeof input.props.lineweight === 'string' ? input.props.lineweight : undefined;
  const visible = withAlpha(color, opacity);
  const stroke = new Style({
    stroke: new Stroke({
      color: visible,
      width: lineweightToWidth(lineweight),
      lineDash: linetypeToDash(resolveLinetype(linetype, input.layerLinetype)),
    }),
    image: input.polygon ? undefined : pointDot(visible),
    zIndex: input.zIndex,
  });
  if (!input.polygon) return [stroke];
  return [
    new Style({fill: new Fill({color: withAlpha(color, POLYGON_FILL_ALPHA * opacity)}), zIndex: FILL_Z_INDEX}),
    stroke,
  ];
}

/** Khóa cache style: mọi thứ làm style khác nhau (màu layer đã nằm trong cache được xóa khi đổi màu). */
export function tileStyleKey(props: TileFeatureProps, polygon: boolean): string {
  const text = (value: unknown) => (typeof value === 'string' ? value : '');
  return [props.layer, polygon ? 'p' : 'l', text(props.color), text(props.linetype), text(props.lineweight)].join('|');
}
