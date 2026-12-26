import {useState} from 'react';
import {CheckCircleIcon, GitMergeIcon, XCircleIcon, QuestionIcon} from '@primer/octicons-react';
import {Box, Button, Dialog, Flash, Heading, Text} from '@primer/react';
import {Link as RouterLink} from 'react-router-dom';

import {ApiError, type Pull} from '../api/client';
import {useMergePull, usePatchPull} from '../api/pullQueries';
import {useBranchProtections} from '../api/protectionQueries';
import {ruleFor} from '../lib/branchProtection';
import {apiErrorText, useT} from '../i18n';
import {objectHistoryPath} from '../lib/objectHistoryPath';

export interface ConflictItem {
  oid: string | null;
  layer?: string | null;
  kind?: string;
}

/** Đọc `details.conflicts` của lỗi 409 merge_conflict; trả null nếu lỗi không phải loại đó. */
export function conflictsOf(error: unknown): {items: ConflictItem[]; count: number} | null {
  if (!(error instanceof ApiError) || error.code !== 'merge_conflict') return null;
  const details = error.details as {conflicts?: unknown; count?: unknown} | undefined;
  const items = Array.isArray(details?.conflicts)
    ? (details.conflicts as ConflictItem[]).filter(item => typeof item?.oid === 'string')
    : [];
  const count = typeof details?.count === 'number' ? details.count : items.length;
  return {items, count};
}

/**
 * Danh sách xung đột hiện trên trang: có ngay khi mở PR (`pull.conflicts`, khi
 * `mergeable = false`); nếu lần merge vừa bị 409 thì lấy danh sách của lỗi đó.
 */
export function conflictListOf(
  pull: {mergeable?: boolean | null; conflicts?: ConflictItem[]},
  error: unknown,
): {items: ConflictItem[]; count: number} {
  const fromError = conflictsOf(error);
  if (fromError !== null && fromError.items.length > 0) return fromError;
  const items = pull.mergeable === false && pull.conflicts !== undefined ? pull.conflicts : [];
  return {items, count: items.length};
}

/**
 * Khối trạng thái merge của PR. Nút Merge chỉ bật khi
 * server báo `mergeable = true` và người dùng có quyền Write; có hộp xác nhận,
 * chống bấm đúp, và chỉ báo thành công khi server trả 200.
 */
export function MergeBox({
  owner,
  repo,
  pull,
  canWrite,
  canClose,
}: {
  owner: string;
  repo: string;
  pull: Pull;
  canWrite: boolean;
  canClose: boolean;
}) {
  const t = useT();
  const [confirming, setConfirming] = useState(false);
  const merge = useMergePull(owner, repo, pull.number);
  const patch = usePatchPull(owner, repo, pull.number);
  const mergeConflict = conflictsOf(merge.error);
  const conflicts = conflictListOf(pull, merge.error);
  const pending = merge.isPending || patch.isPending;
  // Nhánh đích yêu cầu lượt duyệt: tính năng duyệt chưa có, nên không merge được.
  const rulesQuery = useBranchProtections(owner, repo);
  const approvalsNeeded = ruleFor(rulesQuery.data ?? [], pull.base)?.requiredApprovals ?? 0;

  if (pull.state === 'merged') {
    return (
      <Box sx={{borderWidth: 1, borderStyle: 'solid', borderColor: 'border.default', borderRadius: 2, p: 3, mb: 3}}>
        <Heading as="h3" sx={{fontSize: 1, mb: 1, display: 'flex', gap: 2, alignItems: 'center'}}>
          <GitMergeIcon aria-hidden="true" /> {t('pulls.merge.mergedTitle')}
        </Heading>
        <Text as="p" sx={{m: 0, fontSize: 1}}>
          {pull.mergeCommit
            ? t.rich('pulls.merge.mergedIntoAt', {
                base: <span className="mono">{pull.base}</span>,
                commit: (
                  <RouterLink to={`/${owner}/${repo}/commit/${pull.mergeCommit}`} className="mono">
                    {pull.mergeCommit.slice(0, 8)}
                  </RouterLink>
                ),
              })
            : t.rich('pulls.merge.mergedInto', {base: <span className="mono">{pull.base}</span>})}
        </Text>
      </Box>
    );
  }

  if (pull.state === 'closed') {
    return (
      <Box sx={{borderWidth: 1, borderStyle: 'solid', borderColor: 'border.default', borderRadius: 2, p: 3, mb: 3}}>
        <Heading as="h3" sx={{fontSize: 1, mb: 1, display: 'flex', gap: 2, alignItems: 'center'}}>
          <XCircleIcon aria-hidden="true" /> {t('pulls.merge.closedTitle')}
        </Heading>
        <Text as="p" sx={{m: 0, fontSize: 1, color: 'fg.muted'}}>
          {t('pulls.merge.closedBody')}
        </Text>
        {canClose ? (
          <Box sx={{mt: 3}}>
            <Button
              disabled={pending}
              loading={patch.isPending}
              onClick={() => {
                patch.mutate({state: 'open'});
              }}
            >
              {t('pulls.merge.reopen')}
            </Button>
          </Box>
        ) : null}
        {patch.isError ? <ErrorFlash error={patch.error} /> : null}
      </Box>
    );
  }

  // Đang mở: mergeable quyết định nội dung; `null` nghĩa là chưa biết, không được khẳng định.
  const mergeable = pull.mergeable;
  const canMerge = canWrite && mergeable === true && approvalsNeeded === 0 && !pending && !merge.isSuccess;

  return (
    <Box sx={{borderWidth: 1, borderStyle: 'solid', borderColor: 'border.default', borderRadius: 2, p: 3, mb: 3}}>
      {mergeable === true ? (
        <Heading as="h3" sx={{fontSize: 1, mb: 1, display: 'flex', gap: 2, alignItems: 'center'}}>
          <CheckCircleIcon aria-hidden="true" /> {t('pulls.merge.mergeableTitle')}
        </Heading>
      ) : mergeable === false ? (
        <Heading as="h3" sx={{fontSize: 1, mb: 1, display: 'flex', gap: 2, alignItems: 'center'}}>
          <XCircleIcon aria-hidden="true" /> {t('pulls.merge.conflictTitle')}
        </Heading>
      ) : (
        <Heading as="h3" sx={{fontSize: 1, mb: 1, display: 'flex', gap: 2, alignItems: 'center'}}>
          <QuestionIcon aria-hidden="true" /> {t('pulls.merge.unknownTitle')}
        </Heading>
      )}

      <Text as="p" sx={{m: 0, fontSize: 1, color: 'fg.muted'}}>
        {mergeable === true
          ? t('pulls.merge.mergeableBody', {head: pull.head, base: pull.base})
          : mergeable === false
            ? t('pulls.merge.conflictBody')
            : t('pulls.merge.unknownBody')}
      </Text>

      {conflicts.items.length > 0 ? (
        <Box as="ul" sx={{mt: 2, mb: 0, pl: 3, fontSize: 1}} aria-label={t('pulls.merge.conflictList')}>
          {conflicts.items.slice(0, 50).map((item, index) => (
            <Box as="li" key={`${item.oid ?? 'layer'}-${index}`}>
              {item.oid !== null ? (
                <RouterLink to={objectHistoryPath(owner, repo, item.oid, pull.head)} className="mono">
                  {item.oid}
                </RouterLink>
              ) : (
                <span>{t('pulls.merge.layerConflict')}</span>
              )}
              {item.layer ? t('pulls.merge.conflictLayer', {layer: item.layer}) : ''}
            </Box>
          ))}
          {conflicts.count > 50 ? <li>{t('pulls.merge.moreConflicts', {count: conflicts.count - 50})}</li> : null}
        </Box>
      ) : null}

      {approvalsNeeded > 0 ? (
        <Text as="p" sx={{mt: 2, mb: 0, fontSize: 1, color: 'fg.muted'}}>
          {t('pulls.merge.approvalsNeeded', {base: pull.base, count: approvalsNeeded})}
        </Text>
      ) : null}

      {!canWrite ? (
        <Text as="p" sx={{mt: 2, mb: 0, fontSize: 1, color: 'fg.muted'}}>
          {t('pulls.merge.needWrite')}
        </Text>
      ) : null}

      {merge.isError && mergeConflict === null ? <ErrorFlash error={merge.error} /> : null}
      {merge.isError && mergeConflict !== null ? (
        <Flash variant="danger" sx={{mt: 3}} role="alert">
          {t('pulls.merge.conflictFailed')}
        </Flash>
      ) : null}
      {merge.isSuccess ? (
        <Flash variant="success" sx={{mt: 3}} role="status">
          {t('pulls.merge.success')}
        </Flash>
      ) : null}
      {patch.isError ? <ErrorFlash error={patch.error} /> : null}

      <Box sx={{mt: 3, display: 'flex', gap: 2, flexWrap: 'wrap'}}>
        <Button
          variant="primary"
          leadingVisual={GitMergeIcon}
          disabled={!canMerge}
          loading={merge.isPending}
          onClick={() => {
            setConfirming(true);
          }}
        >
          {t('pulls.merge.mergeButton')}
        </Button>
        {canClose ? (
          <Button
            disabled={pending}
            loading={patch.isPending}
            onClick={() => {
              patch.mutate({state: 'closed'});
            }}
          >
            {t('pulls.merge.closeButton')}
          </Button>
        ) : null}
      </Box>

      {confirming ? (
        <Dialog
          title={t('pulls.merge.confirmTitle', {number: pull.number})}
          onClose={() => {
            setConfirming(false);
          }}
          footerButtons={[
            {content: t('common.actions.cancel'), onClick: () => setConfirming(false)},
            {
              content: t('pulls.merge.mergeButton'),
              buttonType: 'primary',
              onClick: () => {
                setConfirming(false);
                merge.mutate();
              },
            },
          ]}
        >
          <Text as="p" sx={{mt: 0}}>
            {t.rich('pulls.merge.confirmBody', {
              base: <span className="mono">{pull.base}</span>,
              head: <span className="mono">{pull.head}</span>,
            })}
          </Text>
        </Dialog>
      ) : null}
    </Box>
  );
}

function ErrorFlash({error}: {error: unknown}) {
  const t = useT();
  const message = apiErrorText(error, t('pulls.merge.unknownError'));
  return (
    <Flash variant="danger" sx={{mt: 3}} role="alert">
      {message}
    </Flash>
  );
}
