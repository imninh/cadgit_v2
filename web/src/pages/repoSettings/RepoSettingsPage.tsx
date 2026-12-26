import {useEffect, useMemo, useRef, useState} from 'react';
import {useQueryClient} from '@tanstack/react-query';
import {Box, Button, Flash, FormControl, Heading, Link, Select, Text, TextInput} from '@primer/react';
import {Link as RouterLink, useNavigate, useParams} from 'react-router-dom';

import {ApiError} from '../../api/client';
import {apiErrorText, apiFieldText, translate, useT} from '../../i18n';
import {useDeleteRepo, useMyPermission, useRepo} from '../../api/queries';
import {ConfirmDialog} from '../../components/ConfirmDialog';
import {
  EPSG_SUGGESTIONS,
  repoGeoref,
  scaleForUnits,
  scaleWarning,
} from '../../components/BasemapToggle';
import {RepoHeader} from '../../components/RepoHeader';
import {RepoTabsBar} from '../../components/RepoTabsBar';
import {ErrorState, LoadingState, NoAccessState} from '../../components/states';
import {hasPermissionAtLeast} from '../../lib/permissions';
import {describeSources} from '../../lib/permissionSources';
import {validateDescription, validateRepoName} from '../../lib/validate';

interface GeorefForm {
  epsg: string;
  originX: string;
  originY: string;
  rotationDeg: string;
  scale: string;
}

interface PatchResult {
  ok: boolean;
  status: number;
  fields: Record<string, string>;
  message: string;
}

/** PATCH repo trực tiếp để đọc `details.fields` của lỗi 422 (hiện dưới đúng ô). */
async function patchRepo(
  owner: string,
  repo: string,
  body: Record<string, unknown>,
): Promise<PatchResult> {
  try {
    const response = await fetch(
      `/api/v1/repos/${encodeURIComponent(owner)}/${encodeURIComponent(repo)}`,
      {
        method: 'PATCH',
        credentials: 'include',
        headers: {'Content-Type': 'application/json'},
        body: JSON.stringify(body),
      },
    );
    const payload = (await response.json().catch(() => null)) as {
      error?: {
        code?: string;
        message?: string;
        details?: {fields?: Array<{path?: string; message?: string}>};
      };
    } | null;
    if (!response.ok) {
      const fields: Record<string, string> = {};
      for (const field of payload?.error?.details?.fields ?? []) {
        const key = String(field.path ?? '').replace(/^georef\./, '');
        if (key !== '') fields[key] = apiFieldText(String(field.message ?? ''));
      }
      const failure =
        payload?.error?.code !== undefined
          ? new ApiError(response.status, payload.error.code, payload.error.message ?? '', null, payload.error.details)
          : null;
      return {ok: false, status: response.status, fields, message: apiErrorText(failure, translate('settings.shared.saveFailed'))};
    }
    return {ok: true, status: response.status, fields: {}, message: ''};
  } catch {
    return {ok: false, status: 0, fields: {}, message: translate('settings.general.networkError')};
  }
}

function validateGeo(form: GeorefForm): Record<string, string> {
  const errors: Record<string, string> = {};
  const epsg = form.epsg.trim();
  if (epsg === '' || !/^\d+$/.test(epsg) || Number(epsg) <= 0) {
    errors.epsg = translate('settings.georef.errEpsg');
  }
  for (const key of ['originX', 'originY', 'rotationDeg', 'scale'] as const) {
    const raw = form[key].trim();
    if (raw === '' || !Number.isFinite(Number(raw))) errors[key] = translate('settings.georef.errFinite');
  }
  if (errors.rotationDeg === undefined && Math.abs(Number(form.rotationDeg)) > 360) {
    errors.rotationDeg = translate('settings.georef.errRotation');
  }
  if (errors.scale === undefined && Number(form.scale) <= 0) {
    errors.scale = translate('settings.georef.errScale');
  }
  return errors;
}

function meridian(value: number, locale: 'vi' | 'en'): string {
  return `${locale === 'vi' ? String(value).replace('.', ',') : String(value)}°`;
}

/**
 * Cài đặt repo: mô tả (Maintain), vị trí địa lý (Maintain), tên/visibility/
 * nhánh mặc định (Admin), vùng nguy hiểm (Admin). `units` chỉ đọc.
 */
export function RepoSettingsPage() {
  const params = useParams();
  const owner = params.owner ?? '';
  const repo = params.repo ?? '';
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const t = useT();

  const repoQuery = useRepo(owner, repo);
  const permissionQuery = useMyPermission(owner, repo, repoQuery.isSuccess);
  const deleteMutation = useDeleteRepo();

  const data = repoQuery.data;
  const initialGeo = useMemo<GeorefForm>(() => {
    const g = repoGeoref(data);
    return {
      epsg: g === null ? '' : String(g.epsg),
      originX: g === null ? '' : String(g.originX),
      originY: g === null ? '' : String(g.originY),
      rotationDeg: g === null ? '0' : String(g.rotationDeg),
      scale: g === null ? String(scaleForUnits(data?.units ?? 'm') ?? 1) : String(g.scale),
    };
  }, [data]);

  const [description, setDescription] = useState<string | null>(null);
  const [name, setName] = useState<string | null>(null);
  const [visibility, setVisibility] = useState<'private' | 'public' | null>(null);
  const [defaultBranch, setDefaultBranch] = useState<string | null>(null);
  const [geo, setGeo] = useState<GeorefForm>(initialGeo);
  const [geoDirty, setGeoDirty] = useState(false);
  const [geoRemoved, setGeoRemoved] = useState(false);
  const [geoErrors, setGeoErrors] = useState<Record<string, string>>({});
  const [nameError, setNameError] = useState<string | null>(null);
  const [branchError, setBranchError] = useState<string | null>(null);
  const [formError, setFormError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);
  const [saving, setSaving] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const deleteTrigger = useRef<HTMLButtonElement | null>(null);
  const nameInput = useRef<HTMLInputElement | null>(null);
  const branchInput = useRef<HTMLInputElement | null>(null);

  useEffect(() => {
    setGeo(initialGeo);
    setGeoDirty(false);
    setGeoRemoved(false);
    setGeoErrors({});
  }, [initialGeo]);

  const permission = permissionQuery.data?.permission ?? data?.myPermission ?? null;
  const canMaintain = hasPermissionAtLeast(permission, 'maintain');
  const canAdmin = hasPermissionAtLeast(permission, 'admin');

  if (repoQuery.isLoading) return <LoadingState label={t('settings.shared.loadingRepo')} />;
  if (repoQuery.isError) {
    const error = repoQuery.error;
    if (error instanceof ApiError && (error.status === 404 || error.status === 401)) {
      return <NoAccessState title={t('settings.shared.repoNotFound')} />;
    }
    return (
      <ErrorState
        message={t('settings.shared.repoLoadFailed')}
        onRetry={() => {
          void repoQuery.refetch();
        }}
      />
    );
  }
  if (data === undefined) return <LoadingState label={t('settings.shared.loadingRepo')} />;
  const repoData = data;
  if (!canMaintain) {
    return (
      <Box>
        <RepoHeader repo={repoData} />
        <RepoTabsBar repo={repoData} current="settings" />
        <Box sx={{py: 3}}>
          <NoAccessState
            title={t('settings.shared.noPermissionTitle')}
            hint={<>{t('settings.general.noPermissionHint', {permission: permission ?? t('settings.shared.none')})}</>}
          />
        </Box>
      </Box>
    );
  }

  const effDescription = description ?? repoData.description ?? '';
  const effName = name ?? repoData.name;
  const effVisibility: 'private' | 'public' = visibility ?? repoData.visibility;
  const effBranch = defaultBranch ?? repoData.defaultBranch;
  const currentGeoref = repoGeoref(repoData);
  const scaleNote = geoRemoved ? null : scaleWarning(repoData.units, Number(geo.scale));

  function invalidateRepo() {
    void queryClient.invalidateQueries({
      queryKey: ['repo', owner.toLowerCase(), repo.toLowerCase()],
    });
    void queryClient.invalidateQueries({queryKey: ['repos']});
  }

  function changeGeo(key: keyof GeorefForm, value: string) {
    setGeo(prev => ({...prev, [key]: value}));
    setGeoDirty(true);
    setGeoRemoved(false);
    setSaved(false);
    setGeoErrors(prev => ({...prev, [key]: ''}));
  }

  async function save() {
    setNameError(null);
    setBranchError(null);
    const badDescription = validateDescription(effDescription);
    if (badDescription !== null) {
      setFormError(badDescription);
      return;
    }
    if (canAdmin) {
      const badName = validateRepoName(effName);
      if (badName !== null) {
        setFormError(null);
        setNameError(badName);
        nameInput.current?.focus();
        return;
      }
    }
    const body: Record<string, unknown> = {
      description: effDescription,
      ...(canAdmin
        ? {name: effName.trim(), visibility: effVisibility, defaultBranch: effBranch.trim()}
        : {}),
    };
    if (geoDirty) {
      if (geoRemoved) {
        body.georef = null;
      } else {
        const localErrors = validateGeo(geo);
        if (Object.keys(localErrors).length > 0) {
          setGeoErrors(localErrors);
          setFormError(null);
          return;
        }
        body.georef = {
          epsg: Number(geo.epsg),
          originX: Number(geo.originX),
          originY: Number(geo.originY),
          rotationDeg: Number(geo.rotationDeg),
          scale: Number(geo.scale),
        };
      }
    }
    setFormError(null);
    setGeoErrors({});
    setSaved(false);
    setSaving(true);
    const result = await patchRepo(repoData.owner.login, repoData.name, body);
    setSaving(false);
    if (!result.ok) {
      // 409 ở route này chỉ có một nghĩa: tên đã có.
      const {name: badName, defaultBranch: badBranch, ...geoFields} = result.fields;
      const nameText = result.status === 409 ? t('account.newRepo.nameExists') : (badName ?? null);
      setNameError(nameText);
      setBranchError(badBranch ?? null);
      // Nút Lưu ở cuối trang, ô sai có thể đã cuộn khuất.
      if (nameText !== null) nameInput.current?.focus();
      else if (badBranch !== undefined) branchInput.current?.focus();
      setGeoErrors(geoFields);
      const shownByField =
        nameText !== null || badBranch !== undefined || Object.keys(geoFields).some(key => key in initialGeo);
      setFormError(shownByField ? null : result.message);
      return;
    }
    setSaved(true);
    setGeoDirty(false);
    setGeoRemoved(false);
    invalidateRepo();
    if (canAdmin && effName.trim() !== repoData.name) {
      navigate(`/${repoData.owner.login}/${effName.trim()}/settings`);
    }
  }

  async function removeGeoref() {
    setFormError(null);
    setGeoErrors({});
    setSaved(false);
    setSaving(true);
    const result = await patchRepo(repoData.owner.login, repoData.name, {georef: null});
    setSaving(false);
    if (!result.ok) {
      setFormError(result.message);
      return;
    }
    setGeo({
      epsg: '',
      originX: '',
      originY: '',
      rotationDeg: '0',
      scale: String(scaleForUnits(repoData.units) ?? 1),
    });
    setGeoDirty(false);
    setGeoRemoved(false);
    setSaved(true);
    invalidateRepo();
  }

  const confirmText = `${repoData.owner.login}/${repoData.name}`;

  return (
    <Box>
      <RepoHeader repo={repoData} />
      <RepoTabsBar repo={repoData} current="settings" />
      <Box sx={{py: 3, maxWidth: '640px'}}>
        <Box
          sx={{
            border: 1,
            borderColor: 'border.default',
            borderRadius: 2,
            bg: 'canvas.subtle',
            px: 3,
            py: 2,
            mb: 3,
            fontSize: 1,
          }}
        >
          {t('settings.general.myPermission')} <Text sx={{fontWeight: '600'}}>{permission ?? t('settings.shared.none')}</Text>
          {permissionQuery.data !== undefined && permissionQuery.data.sources.length > 0 ? (
            <>{t('settings.general.fromSources', {sources: describeSources(permissionQuery.data.sources)})}</>
          ) : null}
          {' · '}
          <Link as={RouterLink} to={`/${repoData.owner.login}/${repoData.name}/settings/access`}>
            {t('settings.general.linkAccess')}
          </Link>
          {' · '}
          <Link as={RouterLink} to={`/${repoData.owner.login}/${repoData.name}/settings/branches`}>
            {t('settings.general.linkBranches')}
          </Link>
          {' · '}
          <Link as={RouterLink} to={`/${repoData.owner.login}/${repoData.name}/settings/impact`}>
            {t('settings.general.linkImpact')}
          </Link>
          {' · '}
          <Link as={RouterLink} to={`/${repoData.owner.login}/${repoData.name}/settings/layers`}>
            {t('settings.general.linkLayers')}
          </Link>
        </Box>
        {formError !== null ? (
          <Flash variant="danger" sx={{mb: 3}} role="alert">
            {formError}
          </Flash>
        ) : null}
        {saved ? (
          <Flash variant="success" sx={{mb: 3}}>
            {t('settings.general.saved')}
          </Flash>
        ) : null}
        <Heading as="h2" sx={{fontSize: 2, mb: 2}}>
          {t('settings.general.heading')}
        </Heading>
        <FormControl>
          <FormControl.Label>{t('settings.general.description')}</FormControl.Label>
          <TextInput
            value={effDescription}
            onChange={e => {
              setDescription(e.target.value);
              setSaved(false);
            }}
            block
          />
        </FormControl>
        {canAdmin ? (
          <>
            <Box sx={{mt: 3}}>
              <FormControl required>
                <FormControl.Label>{t('settings.general.name')}</FormControl.Label>
                <TextInput
                  value={effName}
                  ref={nameInput}
                  onChange={e => {
                    setName(e.target.value);
                    setNameError(null);
                    setSaved(false);
                  }}
                  validationStatus={nameError !== null ? 'error' : undefined}
                  block
                />
                {nameError !== null ? (
                  <FormControl.Validation variant="error">{nameError}</FormControl.Validation>
                ) : null}
              </FormControl>
            </Box>
            <Box sx={{mt: 3}}>
              <FormControl>
                <FormControl.Label>{t('settings.general.visibility')}</FormControl.Label>
                <Select
                  aria-label={t('settings.general.visibility')}
                  value={effVisibility}
                  onChange={e => {
                    const next = e.target.value;
                    if (next === 'private' || next === 'public') {
                      setVisibility(next);
                      setSaved(false);
                    }
                  }}
                  block
                >
                  <Select.Option value="private">{t('settings.general.visibilityPrivate')}</Select.Option>
                  <Select.Option value="public">{t('settings.general.visibilityPublic')}</Select.Option>
                </Select>
              </FormControl>
            </Box>
            <Box sx={{mt: 3}}>
              <FormControl required>
                <FormControl.Label>{t('settings.general.defaultBranch')}</FormControl.Label>
                <TextInput
                  value={effBranch}
                  ref={branchInput}
                  onChange={e => {
                    setDefaultBranch(e.target.value);
                    setBranchError(null);
                    setSaved(false);
                  }}
                  validationStatus={branchError !== null ? 'error' : undefined}
                  block
                />
                {branchError !== null ? (
                  <FormControl.Validation variant="error">{branchError}</FormControl.Validation>
                ) : null}
              </FormControl>
            </Box>
          </>
        ) : null}
        <Box sx={{mt: 3}}>
          <FormControl>
            <FormControl.Label>{t('settings.general.units')}</FormControl.Label>
            <TextInput value={repoData.units} disabled block aria-describedby="units-note" />
            <FormControl.Caption id="units-note">
              {t('settings.general.unitsNote')}
            </FormControl.Caption>
          </FormControl>
        </Box>

        {canMaintain ? (
          <Box
            as="section"
            aria-label={t('settings.georef.heading')}
            sx={{border: 1, borderColor: 'border.default', borderRadius: 2, p: 3, mt: 4}}
          >
            <Heading as="h3" sx={{fontSize: 1, mb: 1}}>
              {t('settings.georef.heading')}
            </Heading>
            <Text sx={{fontSize: 1, color: 'fg.muted', display: 'block', mb: 3}}>
              {t('settings.georef.intro')}
            </Text>
            <datalist id="cadgit-epsg-suggestions">
              {EPSG_SUGGESTIONS.map(suggestion => (
                <option key={suggestion.epsg} value={suggestion.epsg}>
                  {suggestion.label} · {meridian(suggestion.centralMeridian, t.locale)}
                </option>
              ))}
            </datalist>
            <FormControl>
              <FormControl.Label>{t('settings.georef.epsg')}</FormControl.Label>
              <TextInput
                value={geo.epsg}
                list="cadgit-epsg-suggestions"
                placeholder={t('settings.georef.epsgPlaceholder')}
                onChange={e => {
                  changeGeo('epsg', e.target.value);
                }}
                block
              />
              {geoErrors.epsg ? (
                <Text role="alert" sx={{color: 'danger.fg', fontSize: 0, display: 'block'}}>
                  {geoErrors.epsg}
                </Text>
              ) : null}
              <FormControl.Caption>
                {t('settings.georef.epsgHint')}
              </FormControl.Caption>
            </FormControl>
            <Box sx={{display: 'flex', gap: 3, flexWrap: 'wrap', mt: 3}}>
              <Box sx={{flexGrow: 1, minWidth: '180px'}}>
                <FormControl>
                  <FormControl.Label>{t('settings.georef.originX')}</FormControl.Label>
                  <TextInput
                    value={geo.originX}
                    onChange={e => {
                      changeGeo('originX', e.target.value);
                    }}
                    block
                  />
                  {geoErrors.originX ? (
                    <Text role="alert" sx={{color: 'danger.fg', fontSize: 0, display: 'block'}}>
                      {geoErrors.originX}
                    </Text>
                  ) : null}
                </FormControl>
              </Box>
              <Box sx={{flexGrow: 1, minWidth: '180px'}}>
                <FormControl>
                  <FormControl.Label>{t('settings.georef.originY')}</FormControl.Label>
                  <TextInput
                    value={geo.originY}
                    onChange={e => {
                      changeGeo('originY', e.target.value);
                    }}
                    block
                  />
                  {geoErrors.originY ? (
                    <Text role="alert" sx={{color: 'danger.fg', fontSize: 0, display: 'block'}}>
                      {geoErrors.originY}
                    </Text>
                  ) : null}
                </FormControl>
              </Box>
            </Box>
            <Box sx={{display: 'flex', gap: 3, flexWrap: 'wrap', mt: 3}}>
              <Box sx={{flexGrow: 1, minWidth: '180px'}}>
                <FormControl>
                  <FormControl.Label>{t('settings.georef.rotation')}</FormControl.Label>
                  <TextInput
                    value={geo.rotationDeg}
                    onChange={e => {
                      changeGeo('rotationDeg', e.target.value);
                    }}
                    block
                  />
                  {geoErrors.rotationDeg ? (
                    <Text role="alert" sx={{color: 'danger.fg', fontSize: 0, display: 'block'}}>
                      {geoErrors.rotationDeg}
                    </Text>
                  ) : null}
                </FormControl>
              </Box>
              <Box sx={{flexGrow: 1, minWidth: '180px'}}>
                <FormControl>
                  <FormControl.Label>{t('settings.georef.scale')}</FormControl.Label>
                  <TextInput
                    value={geo.scale}
                    onChange={e => {
                      changeGeo('scale', e.target.value);
                    }}
                    block
                  />
                  {geoErrors.scale ? (
                    <Text role="alert" sx={{color: 'danger.fg', fontSize: 0, display: 'block'}}>
                      {geoErrors.scale}
                    </Text>
                  ) : null}
                  {scaleNote !== null ? (
                    <Text sx={{color: 'attention.fg', fontSize: 0, display: 'block'}}>{scaleNote}</Text>
                  ) : null}
                </FormControl>
              </Box>
            </Box>
            {currentGeoref !== null ? (
              <Button size="small" variant="danger" sx={{mt: 3}} onClick={() => void removeGeoref()}>
                {t('settings.georef.remove')}
              </Button>
            ) : null}
          </Box>
        ) : null}

        <Button
          variant="primary"
          disabled={saving}
          onClick={() => {
            void save();
          }}
          sx={{mt: 3}}
        >
          {saving ? t('settings.general.saving') : t('settings.general.save')}
        </Button>
        {canAdmin ? (
          <Box sx={{border: 1, borderColor: 'border.default', borderRadius: 2, p: 3, mt: 4}}>
            <Heading as="h3" sx={{fontSize: 1, mb: 1, color: 'danger.fg'}}>
              {t('settings.general.dangerZone')}
            </Heading>
            <Text sx={{fontSize: 1, display: 'block', mb: 2}}>
              {t('settings.general.dangerNote')}
            </Text>
            <Button variant="danger" ref={deleteTrigger} onClick={() => setConfirmDelete(true)}>
              {t('settings.general.deleteButton', {name: confirmText})}
            </Button>
          </Box>
        ) : null}
      </Box>
      {confirmDelete ? (
        <ConfirmDialog
          title={t('settings.general.deleteTitle', {name: confirmText})}
          description={t('settings.general.deleteDescription')}
          expected={confirmText}
          confirmLabel={t('settings.general.deleteConfirm')}
          triggerRef={deleteTrigger}
          onConfirm={() => {
            setConfirmDelete(false);
            deleteMutation.mutate(
              {owner: repoData.owner.login, repo: repoData.name, confirm: confirmText},
              {
                onSuccess: () => {
                  navigate('/');
                },
                onError: error => {
                  setFormError(apiErrorText(error, t('settings.general.deleteFailed')));
                },
              },
            );
          }}
          onClose={() => {
            setConfirmDelete(false);
          }}
        />
      ) : null}
    </Box>
  );
}
