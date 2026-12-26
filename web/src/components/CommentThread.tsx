import {useState} from 'react';
import {Box, Button, Flash, Link, Text, Textarea} from '@primer/react';
import {Link as RouterLink} from 'react-router-dom';

import {
  useDeleteComment,
  useEditComment,
  usePullComments,
  type PullComment,
} from '../api/commentQueries';
import {apiErrorText, RelativeTime, useT} from '../i18n';
import {objectHistoryPath} from '../lib/objectHistoryPath';
import {Avatar} from './Avatar';
import {EmptyState, ErrorState, LoadingState} from './states';

/**
 * Nội dung bình luận: luôn là văn bản thuần. React tự thoát ký tự, nên
 * `<script>` hay `<img onerror>` hiện nguyên chữ; không dùng `dangerouslySetInnerHTML`.
 */
export function CommentBody({text}: {text: string}) {
  return <Box sx={{fontSize: 1, whiteSpace: 'pre-wrap', overflowWrap: 'anywhere'}}>{text}</Box>;
}

function CommentItem({
  owner,
  repo,
  number,
  comment,
  historyRef,
  mine,
}: {
  owner: string;
  repo: string;
  number: number;
  comment: PullComment;
  historyRef: string | undefined;
  mine: boolean;
}) {
  const t = useT();
  const edit = useEditComment(owner, repo, number);
  const remove = useDeleteComment(owner, repo, number);
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState(comment.body);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const authorName = comment.author.login ?? comment.author.name;
  const failure = edit.error ?? remove.error;

  return (
    <Box
      as="li"
      sx={{
        listStyle: 'none',
        borderWidth: 1,
        borderStyle: 'solid',
        borderColor: 'border.default',
        borderRadius: 2,
        mb: 3,
      }}
    >
      <Box
        sx={{
          display: 'flex',
          alignItems: 'center',
          gap: 2,
          flexWrap: 'wrap',
          px: 3,
          py: 2,
          bg: 'canvas.subtle',
          borderBottom: 1,
          borderColor: 'border.default',
          fontSize: 1,
        }}
      >
        <Avatar login={authorName} kind="user" size={20} />
        <Text sx={{fontWeight: '600'}}>{authorName}</Text>
        <Text sx={{color: 'fg.muted'}}>
          {t.rich('pulls.comments.commented', {time: <RelativeTime datetime={comment.createdAt} />})}
        </Text>
        {comment.updatedAt ? <Text sx={{color: 'fg.muted'}}>{t('pulls.comments.edited')}</Text> : null}
        {comment.oid != null ? (
          <Link
            as={RouterLink}
            to={objectHistoryPath(owner, repo, comment.oid, historyRef)}
            className="mono"
            sx={{fontSize: 0}}
            aria-label={t('pulls.comments.objectLink', {oid: comment.oid})}
          >
            {t('pulls.comments.objectShort', {oid: comment.oid.slice(0, 8)})}
          </Link>
        ) : null}
        <Box sx={{flexGrow: 1}} />
        {mine && !editing && !confirmDelete ? (
          <Box sx={{display: 'flex', gap: 1}}>
            <Button
              size="small"
              onClick={() => {
                setDraft(comment.body);
                setEditing(true);
              }}
            >
              {t('common.actions.edit')}
            </Button>
            <Button
              size="small"
              variant="danger"
              onClick={() => {
                setConfirmDelete(true);
              }}
            >
              {t('common.actions.delete')}
            </Button>
          </Box>
        ) : null}
      </Box>
      <Box sx={{p: 3}}>
        {editing ? (
          <Box
            as="form"
            aria-label={t('pulls.comments.editForm')}
            onSubmit={(event: React.FormEvent) => {
              event.preventDefault();
              if (draft.trim().length === 0) return;
              edit.mutate(
                {id: comment.id, body: draft},
                {
                  onSuccess: () => {
                    setEditing(false);
                  },
                },
              );
            }}
          >
            <Textarea
              block
              rows={4}
              aria-label={t('pulls.comments.bodyLabel')}
              value={draft}
              maxLength={20000}
              onChange={event => {
                setDraft(event.target.value);
              }}
            />
            <Box sx={{display: 'flex', gap: 2, mt: 2}}>
              <Button type="submit" variant="primary" size="small" loading={edit.isPending} disabled={edit.isPending || draft.trim().length === 0}>
                {t('common.actions.save')}
              </Button>
              <Button
                type="button"
                size="small"
                disabled={edit.isPending}
                onClick={() => {
                  setEditing(false);
                }}
              >
                {t('common.actions.cancel')}
              </Button>
            </Box>
          </Box>
        ) : (
          <CommentBody text={comment.body} />
        )}
        {confirmDelete ? (
          <Box sx={{display: 'flex', gap: 2, alignItems: 'center', mt: 2, flexWrap: 'wrap'}}>
            <Text sx={{fontSize: 1}}>{t('pulls.comments.confirmDelete')}</Text>
            <Button
              size="small"
              variant="danger"
              loading={remove.isPending}
              disabled={remove.isPending}
              onClick={() => {
                remove.mutate(comment.id, {
                  onError: () => {
                    setConfirmDelete(false);
                  },
                });
              }}
            >
              {t('pulls.comments.confirmDeleteButton')}
            </Button>
            <Button
              size="small"
              disabled={remove.isPending}
              onClick={() => {
                setConfirmDelete(false);
              }}
            >
              {t('common.actions.cancel')}
            </Button>
          </Box>
        ) : null}
        {failure !== null ? (
          <Flash variant="danger" sx={{mt: 2}} role="alert">
            {apiErrorText(failure, t('pulls.comments.actionFailed'))}
          </Flash>
        ) : null}
      </Box>
    </Box>
  );
}

/** Luồng bình luận của một pull request (tab Conversation). */
export function CommentThread({
  owner,
  repo,
  number,
  historyRef,
  meLogin,
}: {
  owner: string;
  repo: string;
  number: number;
  /** Commit hoặc nhánh của PR để xem lịch sử object được nhắc tới. Không đặt thì là nhánh mặc định. */
  historyRef?: string | undefined;
  meLogin: string | undefined;
}) {
  const t = useT();
  const commentsQuery = usePullComments(owner, repo, number);
  if (commentsQuery.isLoading) return <LoadingState label={t('pulls.comments.loading')} />;
  if (commentsQuery.isError || commentsQuery.data === undefined) {
    return (
      <ErrorState
        message={t('pulls.comments.loadFailed')}
        onRetry={() => {
          void commentsQuery.refetch();
        }}
      />
    );
  }
  const comments = commentsQuery.data;
  if (comments.length === 0) {
    return <EmptyState title={t('pulls.comments.emptyTitle')} description={t('pulls.comments.emptyDescription')} />;
  }
  return (
    <Box as="ul" aria-label={t('pulls.comments.list')} sx={{m: 0, p: 0}}>
      {comments.map(comment => (
        <CommentItem
          key={comment.id}
          owner={owner}
          repo={repo}
          number={number}
          comment={comment}
          historyRef={historyRef}
          mine={meLogin !== undefined && meLogin === comment.author.login}
        />
      ))}
    </Box>
  );
}
