import {useState} from 'react';
import type {FormEvent} from 'react';
import {CheckIcon, CopyIcon, KeyIcon, TrashIcon} from '@primer/octicons-react';
import {Box, Button, Dialog, Flash, FormControl, Heading, Text, TextInput} from '@primer/react';

import {useCreateToken, useRevokeToken, useTokens} from '../api/queries';
import {Breadcrumb} from '../components/Breadcrumb';
import {ConfirmDialog} from '../components/ConfirmDialog';
import {EmptyState, ErrorState, LoadingState} from '../components/states';
import {copyText} from '../lib/clipboard';
import {useRef} from 'react';
import {apiErrorText, RelativeTime, useT} from '../i18n';

/**
 * Trang token cá nhân (`/settings/tokens`, cần đăng nhập): tạo token, hiện
 * giá trị ĐÚNG MỘT LẦN trong hộp có nút sao chép (tải lại là mất, server
 * chỉ lưu bản băm), danh sách + thu hồi có xác nhận.
 */
export function TokensPage() {
  const t = useT();
  const tokensQuery = useTokens();
  const createMutation = useCreateToken();
  const revokeMutation = useRevokeToken();

  const [name, setName] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [revealed, setRevealed] = useState<{id: number; name: string; token: string} | null>(null);
  const [copied, setCopied] = useState(false);
  const [revokeId, setRevokeId] = useState<number | null>(null);
  const revokeTrigger = useRef<HTMLButtonElement | null>(null);

  const tokens = tokensQuery.data ?? [];

  async function onCreate(event: FormEvent) {
    event.preventDefault();
    const trimmed = name.trim();
    if (trimmed === '') {
      setFormError(t('account.tokens.nameEmpty'));
      return;
    }
    if (trimmed.length > 100) {
      setFormError(t('account.tokens.nameTooLong'));
      return;
    }
    setFormError(null);
    try {
      const created = await createMutation.mutateAsync({name: trimmed});
      setName('');
      setCopied(false);
      setRevealed({id: created.id, name: created.name, token: created.token});
    } catch (error) {
      setFormError(apiErrorText(error, t('account.tokens.createFailed')));
    }
  }

  async function copyRevealed() {
    if (revealed === null) return;
    const ok = await copyText(revealed.token);
    setCopied(ok);
  }

  return (
    <Box sx={{maxWidth: '720px'}}>
      <Breadcrumb items={[{label: t('account.home'), to: '/'}, {label: t('account.tokens.breadcrumb')}]} />
      <Heading as="h1" sx={{fontSize: 4, fontWeight: '600', mb: 1}}>
        {t('account.tokens.title')}
      </Heading>
      <Text sx={{color: 'fg.muted', display: 'block', mb: 3}}>
        {t.rich('account.tokens.intro', {
          login: <Text className="mono">CG_LOGIN</Text>,
          cli: <Text className="mono">cadgit login --token</Text>,
        })}
      </Text>
      {formError !== null ? (
        <Flash variant="danger" sx={{mb: 3}} role="alert">
          {formError}
        </Flash>
      ) : null}
      <Box
        as="form"
        onSubmit={e => {
          void onCreate(e);
        }}
        sx={{display: 'flex', gap: 2, alignItems: 'flex-end', mb: 3, maxWidth: '480px'}}
      >
        <Box sx={{flexGrow: 1}}>
          <FormControl required id="token-name">
            <FormControl.Label>{t('account.tokens.nameLabel')}</FormControl.Label>
            <TextInput
              value={name}
              onChange={e => {
                setName(e.target.value);
                setFormError(null);
              }}
              placeholder="may-tram-ve"
              aria-label={t('account.tokens.nameLabel')}
              block
            />
          </FormControl>
        </Box>
        <Button type="submit" variant="primary" disabled={createMutation.isPending}>
          {createMutation.isPending ? t('account.tokens.creating') : t('account.tokens.create')}
        </Button>
      </Box>
      {tokensQuery.isLoading ? (
        <LoadingState label={t('account.tokens.loading')} />
      ) : tokensQuery.isError ? (
        <ErrorState
          message={t('account.tokens.loadFailed')}
          onRetry={() => {
            void tokensQuery.refetch();
          }}
        />
      ) : tokens.length === 0 ? (
        <EmptyState title={t('account.tokens.empty')} />
      ) : (
        <Box
          as="ul"
          sx={{listStyle: 'none', m: 0, p: 0, border: 1, borderColor: 'border.default', borderRadius: 2}}
        >
          {tokens.map(token => (
            <Box
              as="li"
              key={token.id}
              sx={{
                p: 2,
                display: 'flex',
                alignItems: 'center',
                gap: 2,
                borderBottom: '1px solid var(--borderColor-default)',
                '&:last-child': {borderBottom: 0},
                flexWrap: 'wrap',
              }}
            >
              <KeyIcon size={16} aria-hidden="true" />
              <Box sx={{minWidth: '160px'}}>
                <Text sx={{fontWeight: '600', display: 'block'}}>{token.name}</Text>
                <Text className="mono" sx={{color: 'fg.muted', fontSize: 1}}>
                  {token.prefix}…
                </Text>
              </Box>
              <Box sx={{flexGrow: 1}} />
              <Text sx={{color: 'fg.muted', fontSize: 1}}>
                {t('account.tokens.created')} <RelativeTime datetime={token.createdAt} />
                {token.lastUsedAt !== undefined && token.lastUsedAt !== null
                  ? (
                    <>
                      {' '}· {t('account.tokens.lastUsed')} <RelativeTime datetime={token.lastUsedAt} />
                    </>
                  )
                  : t('account.tokens.neverUsed')}
              </Text>
              <Button
                size="small"
                variant="danger"
                leadingVisual={TrashIcon}
                ref={revokeId === token.id ? revokeTrigger : undefined}
                disabled={revokeMutation.isPending}
                onClick={() => {
                  setRevokeId(token.id);
                }}
              >
                {t('account.tokens.revoke')}
              </Button>
            </Box>
          ))}
        </Box>
      )}
      {revealed !== null ? (
        <Dialog
          title={t('account.tokens.copyNow')}
          onClose={() => {
            setRevealed(null);
          }}
          footerButtons={[{content: t('account.tokens.savedDone'), onClick: () => setRevealed(null)}]}
        >
          <Flash variant="warning" sx={{mb: 2}}>
            {t('account.tokens.onlyOnce')}
          </Flash>
          <Box
            sx={{
              display: 'flex',
              alignItems: 'center',
              gap: 2,
              border: 1,
              borderColor: 'border.default',
              borderRadius: 2,
              bg: 'canvas.subtle',
              p: 2,
            }}
          >
            <Text className="mono" sx={{flexGrow: 1, overflowWrap: 'anywhere'}}>
              {revealed.token}
            </Text>
            <Button
              size="small"
              leadingVisual={copied ? CheckIcon : CopyIcon}
              onClick={() => {
                void copyRevealed();
              }}
              aria-live="polite"
            >
              {copied ? t('account.tokens.copied') : t('account.tokens.copy')}
            </Button>
          </Box>
        </Dialog>
      ) : null}
      {revokeId !== null ? (
        <ConfirmDialog
          title={t('account.tokens.revokeTitle')}
          description={t('account.tokens.revokeDescription')}
          expected={String(revokeId)}
          confirmLabel={t('account.tokens.revoke')}
          triggerRef={revokeTrigger}
          onConfirm={() => {
            const id = revokeId;
            setRevokeId(null);
            revokeMutation.mutate({id});
          }}
          onClose={() => {
            setRevokeId(null);
          }}
        />
      ) : null}
    </Box>
  );
}
