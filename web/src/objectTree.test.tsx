import {screen} from '@testing-library/react';
import {describe, expect, it, vi} from 'vitest';

import type {DisplayFeature, LayerSummary} from './api/client';
import {ObjectTree} from './components/ObjectTree';
import {OBJECT_PAGE_SIZE, buildObjectRows, type ObjectRow} from './lib/objectList';
import {renderWithProviders, user} from './testing';

function feature(oid: string, layer: string, type = 'Line'): DisplayFeature {
  return {
    type: 'Feature',
    geometry: {type: 'LineString', coordinates: [[0, 0], [10, 5]]},
    properties: {oid, layer, type},
  };
}

function layer(key: string, name: string): LayerSummary {
  return {key, name, objectCount: 0, props: {color: 'aci:7'}};
}

const layers = [layer('NHA', 'Nhà'), layer('DUONG', 'Đường')];

function renderTree(
  features: DisplayFeature[],
  callbacks: {
    onPick?: (row: ObjectRow) => void;
    onHover?: (oid: string | null) => void;
  } = {},
) {
  const rows = buildObjectRows(features, layers);
  return renderWithProviders(
    <ObjectTree
      rows={rows}
      layers={layers}
      dark={false}
      hoveredOid={null}
      selectedOid={null}
      onHover={callbacks.onHover ?? (() => {})}
      onPick={callbacks.onPick ?? (() => {})}
    />,
  );
}

describe('cây object theo label', () => {
  it('nhóm theo label, hiện đếm đúng và mở label nhiều object nhất', async () => {
    renderTree([
      feature('11111111-0000', 'NHA'),
      feature('22222222-0000', 'NHA', 'Circle'),
      feature('33333333-0000', 'DUONG'),
      feature('44444444-0000', 'DUONG'),
      feature('55555555-0000', 'DUONG'),
    ]);
    expect(screen.getByRole('tree', {name: 'Danh sách object theo label'})).toBeInTheDocument();
    expect(screen.getByText('Nhà')).toBeInTheDocument();
    expect(screen.getByText('Đường')).toBeInTheDocument();
    expect(screen.getByText('2 object')).toBeInTheDocument();
    expect(screen.getByText('3 object')).toBeInTheDocument();
    // Layer DUONG nhiều object hơn nên mở trước.
    expect(await screen.findByText('33333333')).toBeInTheDocument();
    expect(screen.queryByText('11111111')).not.toBeInTheDocument();
  });

  it('khối chèn là một dòng, có biểu tượng riêng', async () => {
    renderTree([feature('11111111-0000', 'NHA', 'BlockReference')]);
    const row = (await screen.findByText('11111111')).closest('[role="treeitem"]');
    expect(row).toHaveTextContent('BlockReference');
    expect(row?.querySelector('.octicon-package')).not.toBeNull();
  });

  it('bấm dòng gọi onPick với đúng object; rê chuột gọi onHover', async () => {
    const onPick = vi.fn();
    const onHover = vi.fn();
    renderTree(
      [feature('11111111-0000', 'NHA'), feature('22222222-0000', 'NHA')],
      {onPick, onHover},
    );
    const row = (await screen.findByText('11111111')).closest('[role="treeitem"]');
    expect(row).not.toBeNull();
    await user.hover(row as HTMLElement);
    expect(onHover).toHaveBeenCalledWith('11111111-0000');
    await user.click(row as HTMLElement);
    expect(onPick).toHaveBeenCalledTimes(1);
    expect(onPick.mock.calls[0]?.[0]).toMatchObject({oid: '11111111-0000'});
  });

  it('bàn phím: mũi tên xuống rồi Enter chọn object', async () => {
    const onPick = vi.fn();
    renderTree(
      [feature('11111111-0000', 'NHA'), feature('22222222-0000', 'NHA')],
      {onPick},
    );
    await screen.findByText('11111111');
    const layerItem = screen.getByText('Nhà').closest('[role="treeitem"]') as HTMLElement;
    layerItem.focus();
    await user.keyboard('{ArrowDown}{Enter}');
    expect(onPick).toHaveBeenCalledTimes(1);
    expect(onPick.mock.calls[0]?.[0]).toMatchObject({oid: '11111111-0000'});
  });

  it('mở/đóng label bằng bấm tiêu đề', async () => {
    renderTree([feature('11111111-0000', 'NHA')]);
    await screen.findByText('11111111');
    const layerItem = screen.getByText('Nhà').closest('[role="treeitem"]') as HTMLElement;
    await user.click(layerItem);
    expect(screen.queryByText('11111111')).not.toBeInTheDocument();
    await user.click(layerItem);
    expect(await screen.findByText('11111111')).toBeInTheDocument();
  });

  it('24.000 object: chỉ dựng một trang mỗi label, có nút Hiện thêm', async () => {
    const features: DisplayFeature[] = [];
    for (let index = 0; index < 24000; index++) {
      features.push(feature(`oid-${String(index).padStart(8, '0')}`, 'NHA'));
    }
    renderTree(features);
    const more = await screen.findByText(/Hiện thêm/);
    expect(more).toBeInTheDocument();
    // 1 tiêu đề layer + tối đa OBJECT_PAGE_SIZE dòng + 1 nút Hiện thêm.
    expect(screen.getAllByRole('treeitem').length).toBeLessThanOrEqual(OBJECT_PAGE_SIZE + 2);
    await user.click(more);
    expect(screen.getAllByRole('treeitem').length).toBeGreaterThan(OBJECT_PAGE_SIZE + 2);
  });
});
