import {fireEvent, screen} from '@testing-library/react';
import {describe, expect, it, vi} from 'vitest';

import type {LayerSummary} from '../api/client';
import {DISPLAY_PALETTE, EMPTY_DISPLAY, setLayerDisplay, type DisplaySettings} from '../lib/displaySettings';
import {renderWithProviders, user} from '../testing';
import {LayerDisplayPopover} from './LayerDisplayPopover';
import {LayerList} from './LayerList';
import {TypeFilter} from './TypeFilter';

const COLOR = DISPLAY_PALETTE[2] as string;

function renderPopover(value = {}) {
  const onChange = vi.fn();
  const onReset = vi.fn();
  renderWithProviders(
    <LayerDisplayPopover
      layerKey="NHA"
      layerName="Nhà"
      defaultColor="#0969da"
      value={value}
      onChange={onChange}
      onReset={onReset}
    />,
  );
  return {onChange, onReset};
}

describe('LayerDisplayPopover', () => {
  it('chọn màu, kéo độ đục, tắt chữ đều báo ngay', async () => {
    const {onChange} = renderPopover();
    await user.click(screen.getByRole('button', {name: `Màu ${COLOR}`}));
    expect(onChange).toHaveBeenLastCalledWith({color: COLOR});
    fireEvent.change(screen.getByRole('slider'), {target: {value: '35'}});
    expect(onChange).toHaveBeenLastCalledWith({opacity: 35});
    await user.click(screen.getByRole('checkbox', {name: /Hiện chữ/}));
    expect(onChange).toHaveBeenLastCalledWith({hideText: true});
  });

  it('ô màu đang chọn có aria-pressed, không chỉ khác màu', () => {
    renderPopover({color: COLOR});
    expect(screen.getByRole('button', {name: `Màu ${COLOR}`})).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('button', {name: 'Màu AutoCAD của label'})).toHaveAttribute('aria-pressed', 'false');
  });

  it('chọn màu AutoCAD của label thì gửi color null', async () => {
    const {onChange} = renderPopover({color: COLOR});
    await user.click(screen.getByRole('button', {name: 'Màu AutoCAD của label'}));
    expect(onChange).toHaveBeenLastCalledWith({color: null});
  });

  it('nút đặt lại tắt khi đang mặc định, bấm được khi đã tùy chỉnh', async () => {
    const first = renderPopover();
    expect(screen.getByRole('button', {name: 'Đặt lại mặc định'})).toBeDisabled();
    first.onReset.mockClear();
    document.body.innerHTML = '';
    const second = renderPopover({opacity: 20});
    await user.click(screen.getByRole('button', {name: 'Đặt lại mặc định'}));
    expect(second.onReset).toHaveBeenCalledTimes(1);
  });

  it('bản English không có chữ có dấu', () => {
    renderWithProviders(
      <LayerDisplayPopover
        layerKey="NHA"
        layerName="House"
        defaultColor="#0969da"
        value={{}}
        onChange={() => undefined}
        onReset={() => undefined}
      />,
      '/',
      'en',
    );
    expect(screen.getByRole('button', {name: 'Reset to default'})).toBeInTheDocument();
    expect(document.body.textContent).not.toMatch(/[À-ỹ]/);
  });
});

describe('LayerList với tùy chỉnh', () => {
  const layers: LayerSummary[] = [{key: 'NHA', name: 'Nhà', objectCount: 3, props: {color: 'aci:1'}}];

  function Harness({initial}: {initial: DisplaySettings}) {
    let state = initial;
    return (
      <LayerList
        layers={layers}
        visible={new Set(['NHA'])}
        soloKey={null}
        dark={false}
        onToggle={() => undefined}
        onSolo={() => undefined}
        display={state}
        onDisplayChange={update => {
          state = update(state);
        }}
      />
    );
  }

  it('mở bảng bằng nút, bàn phím dùng được, đóng lại bằng nút đó', async () => {
    renderWithProviders(<Harness initial={EMPTY_DISPLAY} />);
    const button = screen.getByRole('button', {name: 'Tùy chỉnh hiển thị label Nhà'});
    expect(button).toHaveAttribute('aria-expanded', 'false');
    button.focus();
    await user.keyboard('{Enter}');
    expect(screen.getByRole('group', {name: 'Tùy chỉnh hiển thị của label Nhà'})).toBeInTheDocument();
    expect(button).toHaveAttribute('aria-expanded', 'true');
    await user.keyboard('{Enter}');
    expect(screen.queryByRole('group', {name: 'Tùy chỉnh hiển thị của label Nhà'})).toBeNull();
  });

  it('label đã tùy chỉnh có nhãn chữ "Đã tùy chỉnh"', () => {
    renderWithProviders(<Harness initial={setLayerDisplay(EMPTY_DISPLAY, 'NHA', {opacity: 50})} />);
    expect(screen.getByText('Đã tùy chỉnh')).toBeInTheDocument();
  });

  it('không có nhãn khi đang mặc định', () => {
    renderWithProviders(<Harness initial={EMPTY_DISPLAY} />);
    expect(screen.queryByText('Đã tùy chỉnh')).toBeNull();
  });
});

describe('TypeFilter', () => {
  const types = [
    {type: 'Line', count: 3},
    {type: 'Text', count: 1},
  ];

  it('hiện số lượng theo kiểu và báo khi bỏ chọn', async () => {
    const onToggle = vi.fn();
    renderWithProviders(
      <TypeFilter types={types} display={EMPTY_DISPLAY} onToggle={onToggle} onResetAll={() => undefined} />,
    );
    expect(screen.getByText('3 object')).toBeInTheDocument();
    expect(screen.getByText('1 object')).toBeInTheDocument();
    await user.click(screen.getByRole('checkbox', {name: 'Hiện kiểu Line'}));
    expect(onToggle).toHaveBeenCalledWith('Line', true);
  });

  it('kiểu đang ẩn bỏ tích, có chữ đếm, nút đặt lại cả kho bấm được', async () => {
    const onResetAll = vi.fn();
    renderWithProviders(
      <TypeFilter
        types={types}
        display={{layers: {}, hiddenTypes: ['Text']}}
        onToggle={() => undefined}
        onResetAll={onResetAll}
      />,
    );
    expect(screen.getByRole('checkbox', {name: 'Hiện kiểu Text'})).not.toBeChecked();
    expect(screen.getByText('1 kiểu đang ẩn')).toBeInTheDocument();
    await user.click(screen.getByRole('button', {name: /Đặt lại mặc định cho cả kho/}));
    expect(onResetAll).toHaveBeenCalledTimes(1);
  });
});
