import {BellIcon, XIcon} from '@primer/octicons-react';
import {Box, Button, Heading, IconButton, Text, TextInput} from '@primer/react';
import {useState} from 'react';

import {useLayerSubscriptions, useUnwatchLayer, useWatchLayer} from '../api/layerSubscriptionQueries';
import {useAuth} from '../auth/AuthContext';
import {useT} from '../i18n';
import {normalizeWatchPattern} from '../lib/layerWatch';

/**
 * Các mẫu layer tôi theo dõi trong kho: thêm theo tên hoặc tiền tố có
 * `*` (ví dụ HIEN_TRANG_*), bỏ từng mẫu. Khi nhánh mặc định đổi layer khớp mẫu,
 * tôi nhận một thông báo (trang Thông báo). Chỉ hiện khi đã đăng nhập.
 */
export function LayerWatchPanel({owner, repo}: {owner: string; repo: string}) {
  const {me} = useAuth();
  const t = useT();
  const query = useLayerSubscriptions(owner, repo, me !== null);
  const watch = useWatchLayer(owner, repo);
  const unwatch = useUnwatchLayer(owner, repo);
  const [text, setText] = useState('');
  const [invalid, setInvalid] = useState(false);

  if (me === null) return null;

  const submit = () => {
    const pattern = normalizeWatchPattern(text);
    if (pattern === null) {
      setInvalid(true);
      return;
    }
    setInvalid(false);
    watch.mutate(pattern, {
      onSuccess: () => {
        setText('');
      },
    });
  };

  return (
    <Box as="section" aria-label={t('repo.watchPanel.title')} sx={{mt: 3}}>
      <Heading as="h2" sx={{fontSize: 1, mb: 1}}>
        {t('repo.watchPanel.title')}
      </Heading>
      <Text sx={{display: 'block', fontSize: 0, color: 'fg.muted', mb: 2}}>
        {t('repo.watchPanel.help')}
      </Text>
      <Box
        as="form"
        onSubmit={(event: React.FormEvent) => {
          event.preventDefault();
          submit();
        }}
        sx={{display: 'flex', gap: 2}}
      >
        <TextInput
          aria-label={t('repo.watchPanel.inputLabel')}
          placeholder="HIEN_TRANG_*"
          value={text}
          onChange={event => {
            setText(event.target.value);
          }}
          block
          sx={{flexGrow: 1}}
          validationStatus={invalid ? 'error' : undefined}
        />
        <Button type="submit" leadingVisual={BellIcon} loading={watch.isPending}>
          {t('repo.watchPanel.submit')}
        </Button>
      </Box>
      {invalid ? (
        <Text role="alert" sx={{display: 'block', fontSize: 0, color: 'danger.fg', mt: 1}}>
          {t('repo.watchPanel.invalid')}
        </Text>
      ) : null}
      {watch.isError ? (
        <Text role="alert" sx={{display: 'block', fontSize: 0, color: 'danger.fg', mt: 1}}>
          {t('repo.watchPanel.addError')}
        </Text>
      ) : null}
      {query.isError ? (
        <Text role="alert" sx={{display: 'block', fontSize: 0, color: 'danger.fg', mt: 1}}>
          {t('repo.watchPanel.loadError')}
        </Text>
      ) : null}
      {query.isSuccess && query.data.length === 0 ? (
        <Text sx={{display: 'block', fontSize: 0, color: 'fg.muted', mt: 2}}>{t('repo.watchPanel.none')}</Text>
      ) : null}
      {query.isSuccess && query.data.length > 0 ? (
        <Box as="ul" aria-label={t('repo.watchPanel.listLabel')} sx={{listStyle: 'none', m: 0, mt: 2, p: 0}}>
          {query.data.map(item => (
            <Box
              as="li"
              key={item.pattern}
              sx={{display: 'flex', alignItems: 'center', gap: 2, py: '2px', fontSize: 1}}
            >
              <Text sx={{fontFamily: 'mono', overflowWrap: 'anywhere', flexGrow: 1}}>{item.pattern}</Text>
              <IconButton
                icon={XIcon}
                size="small"
                variant="invisible"
                aria-label={t('repo.watchPanel.remove', {pattern: item.pattern})}
                disabled={unwatch.isPending}
                onClick={() => {
                  unwatch.mutate(item.pattern);
                }}
              />
            </Box>
          ))}
        </Box>
      ) : null}
    </Box>
  );
}
