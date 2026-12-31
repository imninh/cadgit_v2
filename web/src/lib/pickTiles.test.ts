import RenderFeature from 'ol/render/Feature';
import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';

import {PICK_REST_MS, PICK_TILE_OBJECTS, PickTiles, readUpTo, type TileCoord} from './pickTiles';

const COORD: TileCoord = [7, 0, -1];
const FEATURES = [new RenderFeature('Point', [1, 2], [2], 2, {oid: 'a'}, undefined)];

type Load = ConstructorParameters<typeof PickTiles>[0];

describe('id và hình của ô ảnh thưa', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  const setup = (load: Load = () => Promise.resolve(FEATURES)) => {
    const spy = vi.fn(load);
    return {spy, picks: new PickTiles(spy), ready: vi.fn()};
  };
  const wait = (ms = PICK_REST_MS) => vi.advanceTimersByTimeAsync(ms);

  it('số object lấy từ header; không có header hay header lạ là không biết', () => {
    const {picks} = setup();
    picks.setCount('a', '12');
    picks.setCount('b', null);
    picks.setCount('c', 'x');
    picks.setCount('d', '0');
    expect(['a', 'b', 'c', 'd', 'e'].map(url => picks.countOf(url))).toEqual([12, null, null, 0, null]);
  });

  it('mỗi ô một yêu cầu, dù con trỏ di chuyển nhiều lần trong ô', async () => {
    const {spy, picks, ready} = setup();
    picks.rest('a', COORD, ready);
    await wait(100);
    picks.rest('a', COORD, ready);
    expect(spy).not.toHaveBeenCalled();
    await wait(50);
    expect(spy).toHaveBeenCalledTimes(1);
    expect(spy).toHaveBeenCalledWith('a', COORD, expect.any(AbortSignal));
    expect(ready).toHaveBeenCalledTimes(1);
    expect(picks.featuresOf('a')).toBe(FEATURES);
    expect(picks.featuresOf('b')).toBeUndefined();
  });

  it('rời đi trước 150 ms: không có yêu cầu nào', async () => {
    const {spy, picks, ready} = setup();
    picks.rest('a', COORD, ready);
    await wait(PICK_REST_MS - 1);
    picks.cancel();
    await wait(1000);
    expect(spy).not.toHaveBeenCalled();
  });

  it('sang ô khác hay hủy: bỏ yêu cầu đang chạy, trả lời muộn bị bỏ qua', async () => {
    const answers: Array<(features: RenderFeature[]) => void> = [];
    const signals: AbortSignal[] = [];
    const {spy, picks, ready} = setup(
      (_url, _coord, signal) =>
        new Promise(resolve => {
          signals.push(signal);
          answers.push(resolve);
        }),
    );
    picks.rest('a', COORD, ready);
    await wait();
    picks.rest('b', COORD, ready);
    expect(signals[0]?.aborted).toBe(true);
    answers[0]?.(FEATURES);
    await wait();
    expect(spy).toHaveBeenCalledTimes(2);
    expect(picks.featuresOf('a')).toBeUndefined();
    expect(ready).not.toHaveBeenCalled();
    picks.cancel();
    expect(signals[1]?.aborted).toBe(true);
    // Hủy không phải lỗi: quay lại thì tải lại được.
    picks.rest('a', COORD, ready);
    await wait();
    expect(spy).toHaveBeenCalledTimes(3);
  });

  it('giữ 24 ô, bỏ ô cũ nhất', async () => {
    const {picks, ready} = setup();
    for (let i = 0; i < 25; i += 1) {
      picks.rest(`o${i}`, COORD, ready);
      await wait();
    }
    expect(picks.featuresOf('o0')).toBeUndefined();
    expect(picks.featuresOf('o1')).toBe(FEATURES);
    expect(picks.featuresOf('o24')).toBe(FEATURES);
  });

  it('ô tải lỗi không bị thử lại liên tục; sang ô khác rồi quay lại thì thử lại', async () => {
    let broken = true;
    const {spy, picks, ready} = setup(() => (broken ? Promise.reject(new Error('500')) : Promise.resolve(FEATURES)));
    picks.rest('a', COORD, ready);
    await wait();
    for (let i = 0; i < 5; i += 1) {
      picks.rest('a', COORD, ready);
      await wait();
    }
    expect(spy).toHaveBeenCalledTimes(1);
    expect(ready).not.toHaveBeenCalled();
    broken = false;
    picks.rest('b', COORD, ready);
    await wait();
    picks.rest('a', COORD, ready);
    await wait();
    expect(picks.featuresOf('a')).toBe(FEATURES);
  });

  it('ô tải lỗi được thử lại sau khi con trỏ qua một ô không cần tải (đã có, trống hay dày)', async () => {
    let broken = true;
    const {spy, picks, ready} = setup(() => (broken ? Promise.reject(new Error('500')) : Promise.resolve(FEATURES)));
    picks.rest('a', COORD, ready);
    await wait();
    broken = false;
    // Hủy khi vẫn ở ô đó (bản đồ di chuyển) thì chưa thử lại.
    picks.cancel();
    picks.rest('a', COORD, ready);
    await wait();
    expect(spy).toHaveBeenCalledTimes(1);
    picks.skip();
    picks.rest('a', COORD, ready);
    await wait();
    expect(spy).toHaveBeenCalledTimes(2);
    expect(picks.featuresOf('a')).toBe(FEATURES);
  });
  it('ô quá nặng: không tải lại, cũng không chặn ô khác', async () => {
    const {spy, picks, ready} = setup(url => Promise.resolve(url === 'nang' ? null : FEATURES));
    for (const url of ['nang', 'nhe']) picks.setCount(url, '3');
    picks.setCount('day', String(PICK_TILE_OBJECTS + 1));
    picks.setCount('trong', '0');
    expect(['nang', 'nhe', 'day', 'trong', 'la'].map(url => picks.isLoadable(url))).toEqual([true, true, false, false, false]);
    picks.rest('nang', COORD, ready);
    await wait();
    expect(ready).not.toHaveBeenCalled();
    expect(picks.featuresOf('nang')).toBeUndefined();
    // Ô ảnh tải lại cũng không làm quên.
    picks.setCount('nang', '3');
    expect(picks.isLoadable('nang')).toBe(false);
    picks.rest('nhe', COORD, ready);
    await wait();
    expect(picks.featuresOf('nhe')).toBe(FEATURES);
    expect(spy).toHaveBeenCalledTimes(2);
  });
});

describe('đọc thân trả lời có giới hạn', () => {
  it('đủ nhỏ thì trả nguyên thân; quá giới hạn thì dừng tải', async () => {
    const cancelled = vi.fn();
    let sent = 0;
    const endless = new ReadableStream<Uint8Array>({
      pull(controller) {
        sent += 1;
        controller.enqueue(new Uint8Array(10).fill(sent));
        if (sent > 1000) controller.close();
      },
      cancel: cancelled,
    });
    expect(await readUpTo(new Response(endless), 35)).toBeNull();
    expect(cancelled).toHaveBeenCalledTimes(1);
    expect(sent).toBeLessThan(10);

    const small = await readUpTo(new Response(new Uint8Array([1, 2, 3])), 3);
    expect([...new Uint8Array(small as ArrayBuffer)]).toEqual([1, 2, 3]);
    expect((await readUpTo(new Response(null), 3))?.byteLength).toBe(0);
  });
});
