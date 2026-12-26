import {useState} from 'react';
import {Box, Button, Flash, FormControl, Textarea, TextInput} from '@primer/react';

import {useCreateComment} from '../api/commentQueries';
import {apiErrorText, useT} from '../i18n';

const OID_PATTERN = /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/;
const MAX_LENGTH = 20000;

/**
 * Ô soạn bình luận của pull request: văn bản thuần (không HTML, không Markdown),
 * có thể gắn vào một object bằng `oid`. Giữ nguyên nội dung khi gửi lỗi.
 */
export function CommentBox({owner, repo, number}: {owner: string; repo: string; number: number}) {
  const t = useT();
  const create = useCreateComment(owner, repo, number);
  const [body, setBody] = useState('');
  const [oid, setOid] = useState('');
  const [error, setError] = useState<string | null>(null);

  function submit(event: React.FormEvent) {
    event.preventDefault();
    const text = body.trim();
    const attached = oid.trim();
    if (text.length === 0) {
      setError(t('pulls.comments.empty'));
      return;
    }
    if (body.length > MAX_LENGTH) {
      setError(t('pulls.comments.tooLong', {max: MAX_LENGTH}));
      return;
    }
    if (attached !== '' && !OID_PATTERN.test(attached)) {
      setError(t('pulls.comments.badOid'));
      return;
    }
    setError(null);
    create.mutate(
      {body, oid: attached === '' ? null : attached.toLowerCase()},
      {
        onSuccess: () => {
          setBody('');
          setOid('');
        },
        onError: err => {
          setError(apiErrorText(err, t('pulls.comments.sendFailed')));
        },
      },
    );
  }

  return (
    <Box as="form" onSubmit={submit} aria-label={t('pulls.comments.writeForm')} sx={{mt: 3}}>
      <FormControl id="comment-body">
        <FormControl.Label>{t('pulls.comments.label')}</FormControl.Label>
        <Textarea
          block
          rows={4}
          value={body}
          maxLength={MAX_LENGTH}
          placeholder={t('pulls.comments.placeholder')}
          onChange={event => {
            setBody(event.target.value);
          }}
        />
      </FormControl>
      <FormControl id="comment-oid" sx={{mt: 2}}>
        <FormControl.Label>{t('pulls.comments.oidLabel')}</FormControl.Label>
        <TextInput
          block
          className="mono"
          value={oid}
          onChange={event => {
            setOid(event.target.value);
          }}
        />
      </FormControl>
      {error !== null ? (
        <Flash variant="danger" sx={{mt: 2}} role="alert">
          {error}
        </Flash>
      ) : null}
      <Box sx={{mt: 2}}>
        <Button type="submit" variant="primary" loading={create.isPending} disabled={create.isPending}>
          {t('pulls.comments.submit')}
        </Button>
      </Box>
    </Box>
  );
}
