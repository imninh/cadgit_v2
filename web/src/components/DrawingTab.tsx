import {useCallback, useEffect, useMemo, useRef, useState} from 'react';
import type OlMap from 'ol/Map';
import {Box, Button, Checkbox, Heading, Link, Text, TextInput, Truncate} from '@primer/react';
import {Link as RouterLink, useLocation} from 'react-router-dom';
import {AlertIcon, SearchIcon} from '@primer/octicons-react';

import {api, type DisplayFeature, type FeatureCollection, type Repo} from '../api/client';
import {countFlaggedObjects, useImpactFlags} from '../api/impactQueries';
import {useBranches, useCommitDetail, useFeatures, useLayers, useStats} from '../api/queries';
import {Avatar} from '../components/Avatar';
import {BasemapToggle, repoGeoref, useBasemapPref} from '../components/BasemapToggle';
import {BranchSelector} from '../components/BranchSelector';
import {CloneBox} from '../components/CloneBox';
import {LayerList} from '../components/LayerList';
import {LayerWatchPanel} from '../components/LayerWatchPanel';
import {MapView, selectedObjectFromRow, type SelectedObject} from '../components/MapView';
import {TileMapView} from '../components/TileMapView';
import {ObjectPanel} from '../components/ObjectPanel';
import {ObjectSearch} from '../components/ObjectSearch';
import {ObjectTree} from '../components/ObjectTree';
import {TypeFilter} from '../components/TypeFilter';
import {ImpactFlagsPanel} from '../components/ImpactFlagsPanel';
import {EmptyState, ErrorState, LoadingState} from '../components/states';
import {RelativeTime, useT} from '../i18n';
import {
  countByType,
  effectiveLayerColor,
  resetAllDisplay,
  setTypeHidden,
  useDisplaySettings,
} from '../lib/displaySettings';
import {formatPercent} from '../lib/formatPercent';
import {LAYER_COLOR_TOKENS} from '../lib/layerColor';
import {
  buildObjectRows,
  objectRowFromProperties,
  type LazyLayerState,
  type ObjectRow,
} from '../lib/objectList';
import {shortBranchName} from '../lib/modelProjection';
import {LAYER_LOAD_BUDGET, fetchObjectState} from '../lib/tileLocate';
import {forcedTileMode, shouldUseTiles, totalObjects as sumLayerObjects} from '../lib/tileMode';
import {useColorMode} from '../theme/ColorMode';

const WRITABLE = new Set(['write', 'maintain', 'admin']);
const LEGEND_LIMIT = 12;

/**
 * Tab Bản vẽ theo bố cục trang repo của GitHub.
 *
 * - Thanh: chọn nhánh, "N nhánh" (liên kết tới Branches), ô "Lọc layer…",
 *   nút Clone.
 * - Cột chính (3/4): dòng commit mới nhất, rồi **bản vẽ** (để bản đồ nằm
 *   trong màn hình đầu kể cả khi repo có 70 layer), rồi khung danh sách layer
 *   thu gọn 10 dòng.
 * - Cột phải (1/4): Giới thiệu, Người đóng góp, Kiểu object. Khổ dưới
 *   1012px thì cột phải xuống dưới.
 */
export function DrawingTab({
  owner,
  repo,
  branchParam,
  defaultBranch,
  myPermission,
}: {
  owner: string;
  repo: Repo;
  branchParam: string | null;
  defaultBranch: string;
  myPermission: string;
}) {
  const t = useT();
  const branchesQuery = useBranches(owner, repo.name);
  const {dark} = useColorMode();
  const mapRef = useRef<OlMap | null>(null);
  const georef = useMemo(() => repoGeoref(repo), [repo]);
  const [basemapOn, setBasemapOn] = useBasemapPref(owner, repo.name);
  const [wgsFeatures, setWgsFeatures] = useState<DisplayFeature[] | null>(null);
  /** Lời gọi GeoJSON WGS 84 đã xong (thành công hay lỗi). */
  const [wgsSettled, setWgsSettled] = useState(false);

  const branches = useMemo(() => branchesQuery.data ?? [], [branchesQuery.data]);
  const resolvedBranch = useMemo(() => {
    if (branchParam !== null) return branchParam;
    return defaultBranch;
  }, [branchParam, defaultBranch]);

  const ready = branchesQuery.isSuccess;
  const hasBranches = ready && (branchesQuery.data?.length ?? 0) > 0;
  const isHash = /^[0-9a-f]{64}$/i.test(resolvedBranch);
  const hashDetailQuery = useCommitDetail(owner, repo.name, resolvedBranch, isHash && ready, 1);
  const layersQuery = useLayers(owner, repo.name, resolvedBranch, ready && (hasBranches || isHash));
  // số object lấy từ bảng layer; trên ngưỡng (hoặc ?tiles=1) thì vẽ bằng
  // vector tile, không tải toàn bộ GeoJSON.
  // chỉ gọi /features khi bảng layer đã cho biết bản vẽ dưới ngưỡng, vì
  // gọi rồi hủy thì máy chủ vẫn làm hết việc.
  const location = useLocation();
  const forcedTiles = forcedTileMode(location.search);
  const oidParam = useMemo(() => new URLSearchParams(location.search).get('oid')?.trim().toLowerCase() ?? '', [location.search]);
  const layerObjectTotal = sumLayerObjects(layersQuery.data ?? []);
  const tileMode = layersQuery.isSuccess && shouldUseTiles(layerObjectTotal, forcedTiles);
  const geoJsonMode = layersQuery.isSuccess && !tileMode;
  const featuresQuery = useFeatures(owner, repo.name, resolvedBranch, geoJsonMode);
  const statsQuery = useStats(owner, repo.name, resolvedBranch, ready);
  // cờ "Cần xem lại" của nhánh đang xem (server chỉ ghi cờ cho nhánh mặc định).
  const flagsQuery = useImpactFlags(owner, repo.name, resolvedBranch, 'open', ready && (hasBranches || isHash));
  // tùy chỉnh hiển thị của người xem, lưu ở trình duyệt theo kho.
  const [display, changeDisplay] = useDisplaySettings(owner, repo.name);
  const [showFlagged, setShowFlagged] = useState(true);
  const [flagLayer, setFlagLayer] = useState('');

  const [checked, setChecked] = useState<ReadonlySet<string> | null>(null);
  const [soloKey, setSoloKey] = useState<string | null>(null);
  const [selected, setSelected] = useState<SelectedObject | null>(null);
  const [hoveredOid, setHoveredOid] = useState<string | null>(null);
  const [focus, setFocus] = useState<{oid: string; layer: string | null; signal: number} | null>(null);
  const [layerFilter, setLayerFilter] = useState('');
  const [fitKey, setFitKey] = useState(0);
  // danh sách object theo layer ở chế độ tile (chỉ tải khi mở layer).
  const [lazyRows, setLazyRows] = useState<ReadonlyMap<string, LazyLayerState>>(() => new Map());
  const [oidMissing, setOidMissing] = useState<string | null>(null);
  const handledOidRef = useRef<string | null>(null);

  // Đổi nhánh thì bỏ chọn/solo, hiện lại đủ layer, xóa lọc.
  useEffect(() => {
    setChecked(null);
    setSoloKey(null);
    setSelected(null);
    setHoveredOid(null);
    setFocus(null);
    setLayerFilter('');
    setFlagLayer('');
    setLazyRows(new Map());
    setOidMissing(null);
    handledOidRef.current = null;
  }, [owner, repo, resolvedBranch]);

  // Nạp sẵn GeoJSON WGS 84 (repo có georef mới gọi) để bật nền ngay, không đợi
  // mạng lúc người dùng bấm công tắc. Tắt nền thì dùng dữ liệu bản vẽ như cũ.
  useEffect(() => {
    if (georef === null || !geoJsonMode) {
      setWgsFeatures(null);
      setWgsSettled(false);
      return;
    }
    let cancelled = false;
    const controller = new AbortController();
    setWgsSettled(false);
    void api<FeatureCollection>(
      `/repos/${encodeURIComponent(owner)}/${encodeURIComponent(repo.name)}/features`,
      {query: {ref: resolvedBranch, crs: 'EPSG:4326'}, signal: controller.signal},
    )
      .then(collection => {
        if (!cancelled) setWgsFeatures(collection.features);
      })
      .catch(() => {
        if (!cancelled) setWgsFeatures(null);
      })
      .finally(() => {
        if (!cancelled) setWgsSettled(true);
      });
    return () => {
      cancelled = true;
      controller.abort();
    };
  }, [georef, owner, repo.name, resolvedBranch, geoJsonMode]);

  const activeBasemap = basemapOn && georef !== null && (tileMode || wgsFeatures !== null);
  const layers = useMemo(() => layersQuery.data ?? [], [layersQuery.data]);
  const features = useMemo(
    () => (activeBasemap && wgsFeatures !== null ? wgsFeatures : (featuresQuery.data?.features ?? [])),
    [activeBasemap, wgsFeatures, featuresQuery.data],
  );
  const objectRows = useMemo(() => buildObjectRows(features, layers), [features, layers]);
  // Chế độ tile không có danh sách object: số theo kiểu lấy từ /stats.
  const typeCounts = useMemo(
    () => (tileMode ? [...(statsQuery.data?.objectTypes ?? [])] : countByType(objectRows)),
    [tileMode, statsQuery.data, objectRows],
  );
  const openFlags = useMemo(() => flagsQuery.data?.flags ?? [], [flagsQuery.data]);
  const flaggedOids = useMemo<ReadonlySet<string>>(
    () =>
      new Set(
        showFlagged
          ? openFlags.filter(flag => flagLayer === '' || (flag.targetLayer ?? '') === flagLayer).map(flag => flag.targetOid)
          : [],
      ),
    [openFlags, showFlagged, flagLayer],
  );
  const layerNames = useMemo(() => new Map(layers.map(layer => [layer.key, layer.name])), [layers]);
  const stats = statsQuery.data ?? null;

  /** Chọn một object và đưa bản đồ tới đó (danh sách, ô tìm, liên kết ?oid=). */
  const selectRow = useCallback(
    (row: ObjectRow) => {
      setSelected(selectedObjectFromRow(row, layers, dark));
      setHoveredOid(row.oid);
      setOidMissing(null);
      setFocus(previous => ({oid: row.oid, layer: row.layerKey, signal: (previous?.signal ?? 0) + 1}));
    },
    [layers, dark],
  );

  // P6-18a, chế độ tile: dòng object của các layer đã mở (để tìm theo phần đầu oid).
  const tileRows = useMemo(
    () => [...lazyRows.values()].flatMap(entry => (entry.status === 'ready' ? entry.rows : [])),
    [lazyRows],
  );

  /** Mở một layer trong cây ở chế độ tile: tải `/features` của riêng layer đó nếu không quá lớn. */
  const expandTileLayer = useCallback(
    (key: string) => {
      const current = lazyRows.get(key);
      if (current !== undefined && current.status !== 'error') return;
      const count = layers.find(layer => layer.key === key)?.objectCount ?? 0;
      if (count > LAYER_LOAD_BUDGET) {
        setLazyRows(previous => new Map(previous).set(key, {status: 'tooMany'}));
        return;
      }
      setLazyRows(previous => new Map(previous).set(key, {status: 'loading'}));
      api<FeatureCollection>(`/repos/${encodeURIComponent(owner)}/${encodeURIComponent(repo.name)}/features`, {
        query: {ref: resolvedBranch, layers: key},
      })
        .then(collection => {
          setLazyRows(previous => new Map(previous).set(key, {status: 'ready', rows: buildObjectRows(collection.features, layers)}));
        })
        .catch(() => {
          setLazyRows(previous => new Map(previous).set(key, {status: 'error'}));
        });
    },
    [lazyRows, layers, owner, repo.name, resolvedBranch],
  );

  /** Tìm đủ oid ở chế độ tile: hỏi lịch sử object để biết layer và kiểu. */
  const lookupOid = useCallback(
    async (oid: string): Promise<ObjectRow | null> => {
      const state = await fetchObjectState(owner, repo.name, resolvedBranch, oid);
      if (state === null) return null;
      return objectRowFromProperties({oid, layer: state.layer, type: state.type}, layers);
    },
    [owner, repo.name, resolvedBranch, layers],
  );

  // Liên kết `?oid=`: chọn và đưa bản đồ tới object khi trang mở (cả hai chế độ).
  useEffect(() => {
    if (oidParam === '' || !layersQuery.isSuccess) return;
    const key = `${resolvedBranch}\u0000${oidParam}`;
    if (handledOidRef.current === key) return;
    if (!tileMode) {
      if (!featuresQuery.isSuccess) return;
      // Bật nền thì MapView còn co khung lại khi GeoJSON WGS 84 về: đợi nó để
      // lần phóng tới object không bị ghi đè.
      if (basemapOn && georef !== null && !wgsSettled) return;
      handledOidRef.current = key;
      const row = objectRows.find(item => item.oid === oidParam);
      if (row === undefined) setOidMissing(oidParam);
      else selectRow(row);
      return;
    }
    handledOidRef.current = key;
    lookupOid(oidParam)
      .then(row => {
        if (handledOidRef.current !== key) return;
        if (row === null) setOidMissing(oidParam);
        else selectRow(row);
      })
      .catch(() => {
        if (handledOidRef.current === key) setOidMissing(oidParam);
      });
  }, [
    oidParam,
    layersQuery.isSuccess,
    featuresQuery.isSuccess,
    tileMode,
    resolvedBranch,
    objectRows,
    selectRow,
    lookupOid,
    basemapOn,
    georef,
    wgsSettled,
  ]);

  const needle = layerFilter.trim().toLowerCase();
  const shownLayers = useMemo(
    () =>
      needle === ''
        ? layers
        : layers.filter(
            layer =>
              layer.name.toLowerCase().includes(needle) || layer.key.toLowerCase().includes(needle),
          ),
    [layers, needle],
  );

  const visible: ReadonlySet<string> = useMemo(() => {
    if (checked !== null) return checked;
    return new Set(layers.map(layer => layer.key));
  }, [checked, layers]);

  // Chú giải: chỉ layer đang hiện, nhiều object trước, tối đa 12 chip để không
  // đẩy bản đồ và danh sách layer xuống quá xa khi có 70 layer.
  const legendLayers = useMemo(() => {
    const shown = layers.filter(layer =>
      soloKey === null ? visible.has(layer.key) : soloKey === layer.key,
    );
    return [...shown]
      .sort((left, right) => right.objectCount - left.objectCount || left.name.localeCompare(right.name))
      .slice(0, LEGEND_LIMIT);
  }, [layers, visible, soloKey]);
  const legendShownCount = layers.filter(layer =>
    soloKey === null ? visible.has(layer.key) : soloKey === layer.key,
  ).length;
  const legendHidden = legendShownCount - legendLayers.length;

  if (branchesQuery.isLoading) return <LoadingState label={t('repo.drawing.loadingBranches')} />;
  if (branchesQuery.isError) {
    return (
      <ErrorState
        message={t('repo.drawing.branchesError')}
        onRetry={() => {
          void branchesQuery.refetch();
        }}
      />
    );
  }
  if (branches.length === 0) {
    return WRITABLE.has(myPermission) ? (
      <EmptyState
        title={t('repo.drawing.emptyWritableTitle')}
        description={t('repo.drawing.emptyWritableDescription')}
      />
    ) : (
      <EmptyState title={t('repo.drawing.emptyTitle')} description={t('repo.drawing.emptyDescription')} />
    );
  }

  const headCommit = isHash
    ? (hashDetailQuery.data ?? undefined)
    : (branches.find(branch => shortBranchName(branch.name) === shortBranchName(resolvedBranch))?.commit ??
      branches.find(branch => branch.isDefault)?.commit ??
      branches[0]?.commit);
  if (isHash && hashDetailQuery.isLoading) return <LoadingState label={t('repo.drawing.loadingCommit')} />;
  if (isHash && hashDetailQuery.isError) {
    return (
      <ErrorState
        message={t('repo.drawing.commitError')}
        onRetry={() => {
          void hashDetailQuery.refetch();
        }}
      />
    );
  }
  const loadingData = layersQuery.isLoading || (!tileMode && featuresQuery.isLoading);
  const dataError = layersQuery.isError || (!tileMode && featuresQuery.isError);

  function toggleLayer(key: string) {
    setSoloKey(null);
    setChecked(prev => {
      const base = prev ?? new Set(layers.map(layer => layer.key));
      const next = new Set(base);
      if (next.has(key)) next.delete(key);
      else next.add(key);
      return next;
    });
  }

  function soloLayer(key: string) {
    setSoloKey(prev => (prev === key ? null : key));
    setChecked(null);
  }

  function hideAllLayers() {
    setSoloKey(null);
    setChecked(new Set());
  }

  function showAllLayers() {
    setSoloKey(null);
    setChecked(new Set(layers.map(layer => layer.key)));
  }

  /** Bấm dòng/tìm oid: mở panel + zoom bản đồ tới đúng object. */
  function pickObject(row: ObjectRow) {
    selectRow(row);
  }

  const totalObjects = stats?.objectCount ?? 0;
  const objectTypes = stats?.objectTypes ?? [];

  return (
    <Box>
      <Box sx={{display: 'flex', alignItems: 'center', gap: 3, flexWrap: 'wrap', mb: 3}}>
        <BranchSelector
          owner={owner}
          repo={repo.name}
          branches={branches}
          current={resolvedBranch}
          defaultBranch={defaultBranch}
        />
        <Box sx={{flexGrow: 1}} />
        <TextInput
          leadingVisual={SearchIcon}
          aria-label={t('repo.drawing.filterLabel')}
          placeholder={t('repo.drawing.filterPlaceholder')}
          value={layerFilter}
          onChange={e => {
            setLayerFilter(e.target.value);
          }}
          sx={{width: ['100%', '240px']}}
        />
        <CloneBox owner={owner} repo={repo.name} serverUrl={window.location.origin} />
      </Box>
      {loadingData ? (
        <LoadingState label={t('repo.drawing.loadingData')} />
      ) : dataError ? (
        <ErrorState
          message={t('repo.drawing.dataError')}
          onRetry={() => {
            void layersQuery.refetch();
            void featuresQuery.refetch();
          }}
        />
      ) : layers.length === 0 ? (
        <EmptyState title={t('repo.drawing.noLayersTitle')} description={t('repo.drawing.noLayersDescription')} />
      ) : (
        <Box
          sx={{
            display: 'flex',
            flexDirection: ['column', 'column', 'row'],
            gap: 3,
            alignItems: 'flex-start',
          }}
        >
          <Box sx={{flexGrow: 1, minWidth: 0, width: ['100%', '100%', 'auto']}}>
            {headCommit !== undefined ? (
              <Box
                as="section"
                aria-label={t('repo.drawing.latestCommit')}
                sx={{
                  display: 'flex',
                  alignItems: 'center',
                  gap: 2,
                  p: 2,
                  bg: 'canvas.subtle',
                  border: 1,
                  borderColor: 'border.default',
                  borderRadius: 2,
                  mb: 3,
                  flexWrap: 'wrap',
                }}
              >
                <Avatar login={headCommit.author.login ?? headCommit.author.name} kind="user" size={20} />
                <Text sx={{fontWeight: '600', fontSize: 1}}>{headCommit.author.name}</Text>
                <Truncate title={headCommit.message} sx={{fontSize: 1, maxWidth: '320px'}}>
                  <Link as={RouterLink} to={`/${owner}/${repo.name}/commit/${headCommit.hash}`}>
                    {headCommit.message}
                  </Link>
                </Truncate>
                <Text className="mono" sx={{fontSize: 1, color: 'fg.muted'}}>
                  {headCommit.hash.slice(0, 8)}
                </Text>
                <Text sx={{color: 'fg.muted', fontSize: 1}}>
                  <RelativeTime datetime={headCommit.time} />
                </Text>
                <Box sx={{flexGrow: 1}} />
                {statsQuery.isSuccess && stats !== null ? (
                  <Link
                    as={RouterLink}
                    to={`/${owner}/${repo.name}/commits/${encodeURIComponent(resolvedBranch)}`}
                    sx={{fontSize: 1, fontWeight: '600', whiteSpace: 'nowrap'}}
                  >
                    {t('repo.drawing.commitCount', {count: stats.commitCount})}
                  </Link>
                ) : null}
              </Box>
            ) : null}
            <Box
              as="section"
              aria-label={t('repo.drawing.sectionLabel', {branch: resolvedBranch})}
              sx={{border: 1, borderColor: 'border.default', borderRadius: 2, mb: 3}}
            >
              <Box
                sx={{
                  display: 'flex',
                  alignItems: 'center',
                  gap: 2,
                  p: 2,
                  borderBottom: 1,
                  borderColor: 'border.default',
                  flexWrap: 'wrap',
                }}
              >
                <Heading as="h2" sx={{fontSize: 1}}>
                  {t('repo.drawing.heading', {branch: shortBranchName(resolvedBranch)})}
                </Heading>
                <Text sx={{color: 'fg.muted', fontSize: 1}}>
                  {t('repo.drawing.summary', {layers: layers.length, objects: totalObjects})}
                </Text>
                <Box sx={{flexGrow: 1}} />
                {openFlags.length > 0 ? (
                  <Box as="label" sx={{display: 'flex', alignItems: 'center', gap: 1, fontSize: 1, cursor: 'pointer'}}>
                    <Checkbox
                      checked={showFlagged}
                      onChange={event => {
                        setShowFlagged(event.target.checked);
                      }}
                    />
                    <Box sx={{color: 'attention.fg', display: 'flex'}}>
                      <AlertIcon size={16} aria-hidden="true" />
                    </Box>
                    {t('repo.drawing.needsReview', {count: countFlaggedObjects(openFlags)})}
                  </Box>
                ) : null}
                {georef !== null ? (
                  <BasemapToggle
                    checked={activeBasemap}
                    onChange={setBasemapOn}
                    loading={!tileMode && wgsFeatures === null}
                  />
                ) : null}
                <Button
                  size="small"
                  variant="invisible"
                  onClick={() => {
                    setFitKey(key => key + 1);
                  }}
                >
                  {t('repo.drawing.fitAll')}
                </Button>
              </Box>
              <Box sx={{p: 2}}>
                {tileMode ? (
                  <Text sx={{display: 'block', fontSize: 1, color: 'fg.muted', mb: 2}}>
                    {forcedTiles === true
                      ? t('repo.tiles.forcedNote')
                      : t('repo.tiles.note', {count: layerObjectTotal})}
                  </Text>
                ) : null}
                {oidMissing !== null ? (
                  <Text role="status" sx={{display: 'block', fontSize: 1, color: 'attention.fg', mb: 2}}>
                    {t('repo.tiles.oidMissing', {oid: oidMissing})}
                  </Text>
                ) : null}
                {tileMode && layerObjectTotal > 0 ? (
                  <TileMapView
                    owner={owner}
                    repo={repo.name}
                    refName={resolvedBranch}
                    layers={layers}
                    visible={soloKey === null ? visible : new Set([soloKey])}
                    selectedOid={selected?.oid ?? null}
                    hoveredOid={hoveredOid}
                    dark={dark}
                    onSelect={setSelected}
                    onHover={info => {
                      setHoveredOid(info?.oid ?? null);
                    }}
                    mapRef={mapRef}
                    fitSignal={fitKey}
                    focusOid={focus?.oid ?? null}
                    focusLayer={focus?.layer ?? null}
                    focusSignal={focus?.signal ?? 0}
                    basemapOn={activeBasemap}
                    georef={georef}
                    flaggedOids={flaggedOids}
                    display={display}
                  />
                ) : (tileMode ? layerObjectTotal === 0 : features.length === 0) ? (
                  <EmptyState title={t('repo.drawing.noObjects')} />
                ) : (
                  <MapView
                    layers={layers}
                    features={features}
                    visible={soloKey === null ? visible : new Set([soloKey])}
                    selectedOid={selected?.oid ?? null}
                    hoveredOid={hoveredOid}
                    dark={dark}
                    onSelect={setSelected}
                    onHover={info => {
                      setHoveredOid(info?.oid ?? null);
                    }}
                    mapRef={mapRef}
                    fitSignal={fitKey}
                    focusOid={focus?.oid ?? null}
                    focusSignal={focus?.signal ?? 0}
                    basemapOn={activeBasemap}
                    georef={georef}
                    flaggedOids={flaggedOids}
                    display={display}
                  />
                )}
                <Box
                  sx={{display: 'flex', gap: 2, mt: 2, flexWrap: 'wrap', alignItems: 'center'}}
                  aria-label={t('repo.drawing.legendLabel')}
                >
                  {legendLayers.map(layer => (
                    <Box key={layer.key} sx={{display: 'flex', alignItems: 'center', gap: 1}}>
                      <Box
                        aria-hidden="true"
                        sx={{
                          width: 12,
                          height: 12,
                          borderRadius: '3px',
                          flexShrink: 0,
                          bg: effectiveLayerColor(
                            {key: layer.key, props: (layer.props ?? {}) as {color?: unknown}},
                            display,
                            {dark},
                          ),
                        }}
                      />
                      <Text sx={{fontSize: 1, color: 'fg.muted'}}>{layer.name}</Text>
                    </Box>
                  ))}
                  {legendHidden > 0 ? (
                    <Text sx={{fontSize: 1, color: 'fg.muted'}}>{t('repo.drawing.legendMore', {count: legendHidden})}</Text>
                  ) : null}
                </Box>
                {selected !== null ? (
                  <Box sx={{mt: 2}}>
                    <ObjectPanel
                      info={selected}
                      owner={owner}
                      repo={repo.name}
                      historyRef={shortBranchName(resolvedBranch)}
                      onClose={() => {
                        setSelected(null);
                      }}
                    />
                  </Box>
                ) : null}
              </Box>
            </Box>
            {openFlags.length > 0 ? (
              <ImpactFlagsPanel
                owner={owner}
                repo={repo.name}
                units={repo.units}
                flags={openFlags}
                layerNames={layerNames}
                layerFilter={flagLayer}
                onLayerFilter={setFlagLayer}
                canWrite={WRITABLE.has(myPermission)}
                onShowOnMap={oid => {
                  const layer = openFlags.find(flag => flag.targetOid === oid)?.targetLayer ?? null;
                  setFocus(previous => ({oid, layer, signal: (previous?.signal ?? 0) + 1}));
                  setHoveredOid(oid);
                }}
              />
            ) : null}
            <Box
              as="section"
              aria-label={t('repo.drawing.layerListLabel')}
              sx={{border: 1, borderColor: 'border.default', borderRadius: 2}}
            >
              <Box sx={{p: 2}}>
                <Box sx={{display: 'flex', alignItems: 'center', gap: 2, flexWrap: 'wrap', mb: 2}}>
                  <Heading as="h2" sx={{fontSize: 1}}>
                    {t('repo.drawing.layerHeading', {shown: shownLayers.length, total: layers.length})}
                  </Heading>
                  <Box sx={{flexGrow: 1}} />
                  <Button size="small" variant="invisible" onClick={hideAllLayers}>
                    {t('repo.drawing.hideAll')}
                  </Button>
                  <Button size="small" variant="invisible" onClick={showAllLayers}>
                    {t('repo.drawing.showAll')}
                  </Button>
                </Box>
                <TypeFilter
                  types={typeCounts}
                  display={display}
                  onToggle={(type, hidden) => {
                    changeDisplay(previous => setTypeHidden(previous, type, hidden));
                  }}
                  onResetAll={() => {
                    changeDisplay(resetAllDisplay);
                  }}
                />
                {shownLayers.length === 0 ? (
                  <Text sx={{color: 'fg.muted', fontSize: 1}}>
                    {t('repo.drawing.noLayerMatch', {query: layerFilter.trim()})}
                  </Text>
                ) : (
                  <LayerList
                    layers={shownLayers}
                    visible={visible}
                    soloKey={soloKey}
                    dark={dark}
                    onToggle={toggleLayer}
                    onSolo={soloLayer}
                    watch={{owner, repo: repo.name}}
                    display={display}
                    onDisplayChange={changeDisplay}
                  />
                )}
                <LayerWatchPanel owner={owner} repo={repo.name} />
              </Box>
            </Box>
          </Box>
          <Box sx={{width: ['100%', '100%', '300px'], flexShrink: 0}}>
            <Box
              key={resolvedBranch}
              as="section"
              aria-label={t('repo.drawing.objectsLabel')}
              sx={{mb: 3}}
            >
              <Heading as="h2" sx={{fontSize: 1, mb: 1}}>
                {t('repo.drawing.objectsHeading', {count: tileMode ? layerObjectTotal : objectRows.length})}
              </Heading>
              {tileMode ? (
                <>
                  <Text sx={{display: 'block', fontSize: 1, color: 'fg.muted', mb: 2}}>{t('repo.tiles.objectsNote')}</Text>
                  <ObjectSearch rows={tileRows} onPick={pickObject} lookup={lookupOid} />
                  <Box sx={{mt: 2}}>
                    <ObjectTree
                      rows={tileRows}
                      layers={layers}
                      dark={dark}
                      hoveredOid={hoveredOid}
                      selectedOid={selected?.oid ?? null}
                      onHover={setHoveredOid}
                      onPick={pickObject}
                      lazy={{state: lazyRows, onExpand: expandTileLayer}}
                    />
                  </Box>
                </>
              ) : (
                <>
                  <ObjectSearch rows={objectRows} onPick={pickObject} />
                  <Box sx={{mt: 2}}>
                    <ObjectTree
                      rows={objectRows}
                      layers={layers}
                      dark={dark}
                      hoveredOid={hoveredOid}
                      selectedOid={selected?.oid ?? null}
                      onHover={setHoveredOid}
                      onPick={pickObject}
                    />
                  </Box>
                </>
              )}
            </Box>
            <Box sx={{mb: 3}}>
              <Heading as="h2" sx={{fontSize: 1, mb: 1}}>
                {t('repo.drawing.about')}
              </Heading>
              {repo.description !== null && repo.description !== undefined && repo.description !== '' ? (
                <Text sx={{fontSize: 1, display: 'block', mb: 1}}>{repo.description}</Text>
              ) : (
                <Text sx={{fontSize: 1, color: 'fg.muted', display: 'block', mb: 1}}>
                  {t('repo.drawing.noDescription')}
                </Text>
              )}
              <Text sx={{fontSize: 1, color: 'fg.muted', display: 'block'}}>{t('repo.drawing.units', {units: repo.units})}</Text>
              <Text sx={{fontSize: 1, color: 'fg.muted', display: 'block'}}>
                {t('repo.drawing.aboutSummary', {objects: totalObjects, layers: stats?.layerCount ?? layers.length})}
              </Text>
              <Text sx={{fontSize: 1, color: 'fg.muted', display: 'block'}}>
                {t('repo.drawing.defaultBranch', {branch: defaultBranch})}
              </Text>
            </Box>
            <Box sx={{mb: 3}}>
              <Heading as="h2" sx={{fontSize: 1, mb: 1}}>
                {t('repo.drawing.contributors')}
              </Heading>
              {stats === null || stats.contributors.length === 0 ? (
                <Text sx={{fontSize: 1, color: 'fg.muted'}}>{t('repo.drawing.noCommits')}</Text>
              ) : (
                <Box
                  as="ul"
                  sx={{listStyle: 'none', m: 0, p: 0, display: 'flex', flexDirection: 'column', gap: 1}}
                >
                  {stats.contributors.map(entry => (
                    <Box as="li" key={entry.user.id} sx={{display: 'flex', alignItems: 'center', gap: 2}}>
                      <Avatar login={entry.user.login ?? entry.user.name} kind="user" size={20} />
                      <Text sx={{fontSize: 1, fontWeight: '600'}}>{entry.user.login ?? entry.user.name}</Text>
                      <Box sx={{flexGrow: 1}} />
                      <Text sx={{fontSize: 1, color: 'fg.muted'}}>
                        {t('repo.drawing.contributorCommits', {count: entry.commitCount})}
                      </Text>
                    </Box>
                  ))}
                </Box>
              )}
            </Box>
            <Box>
              <Heading as="h2" sx={{fontSize: 1, mb: 2}}>
                {t('repo.drawing.objectTypes')}
              </Heading>
              {stats === null || totalObjects === 0 ? (
                <Text sx={{fontSize: 1, color: 'fg.muted'}}>{t('repo.drawing.noObjectTypes')}</Text>
              ) : (
                <>
                  <Box sx={{display: 'flex', height: 8, borderRadius: 2, overflow: 'hidden', mb: 2}} aria-hidden="true">
                    {objectTypes.map(entry => (
                      <Box
                        key={entry.type}
                        title={`${entry.type}: ${entry.count}`}
                        sx={{
                          width: `${(entry.count / totalObjects) * 100}%`,
                          minWidth: entry.count > 0 ? 2 : 0,
                          bg: objectTypeToken(entry.type, objectTypes.map(item => item.type)),
                        }}
                      />
                    ))}
                  </Box>
                  <Box
                    as="ul"
                    sx={{listStyle: 'none', m: 0, p: 0, display: 'flex', flexDirection: 'column', gap: 1}}
                  >
                    {objectTypes.map(entry => (
                      <Box as="li" key={entry.type} sx={{display: 'flex', alignItems: 'center', gap: 2}}>
                        <Box
                          aria-hidden="true"
                          sx={{
                            width: 12,
                            height: 12,
                            borderRadius: 2,
                            flexShrink: 0,
                            bg: objectTypeToken(entry.type, objectTypes.map(item => item.type)),
                          }}
                        />
                        <Text sx={{fontSize: 1, fontWeight: '600'}}>{entry.type}</Text>
                        <Box sx={{flexGrow: 1}} />
                        <Text sx={{fontSize: 1, color: 'fg.muted'}}>
                          {formatPercent(entry.count, totalObjects)}
                        </Text>
                      </Box>
                    ))}
                  </Box>
                </>
              )}
            </Box>
          </Box>
        </Box>
      )}
    </Box>
  );
}

/** Token màu cho một kiểu entity: chia đều theo thứ tự tên (ổn định). */
function objectTypeToken(type: string, ordered: readonly string[]): string {
  const position = ordered.indexOf(type);
  return LAYER_COLOR_TOKENS[(position === -1 ? 0 : position) % LAYER_COLOR_TOKENS.length] as string;
}
