import {SearchIcon} from '@primer/octicons-react';
import {Box, Button, Text, TextInput} from '@primer/react';
import {useEffect, useMemo, useRef, useState} from 'react';

import {useT} from '../i18n';
import {searchObjects, type ObjectRow} from '../lib/objectList';
import {isFullOid} from '../lib/tileLocate';

/**
 * Ô tìm object theo oid: nhận đủ hoặc phần đầu oid, ít nhất 4 ký tự.
 * Một kết quả thì chọn + zoom ngay; nhiều kết quả thì liệt kê để chọn.
 *
 * Chế độ tile: `rows` chỉ gồm các layer đã tải; gõ đủ oid mà không
 * có trong đó thì hỏi máy chủ bằng `lookup` (lịch sử object).
 */
export function ObjectSearch({
  rows,
  onPick,
  lookup,
}: {
  rows: readonly ObjectRow[];
  onPick: (row: ObjectRow) => void;
  lookup?: (oid: string) => Promise<ObjectRow | null>;
}) {
  const t = useT();
  const [query, setQuery] = useState('');
  const local = useMemo(() => searchObjects(rows, query), [rows, query]);
  const lastAuto = useRef<string | null>(null);
  const firstOption = useRef<HTMLButtonElement | null>(null);
  const trimmed = query.trim();
  const [remote, setRemote] = useState<{query: string; loading: boolean; row: ObjectRow | null} | null>(null);
  const remoteQuery = lookup !== undefined && local.length === 0 && isFullOid(trimmed) ? trimmed.toLowerCase() : null;

  useEffect(() => {
    if (remoteQuery === null || lookup === undefined) {
      setRemote(null);
      return;
    }
    let cancelled = false;
    setRemote({query: remoteQuery, loading: true, row: null});
    lookup(remoteQuery)
      .then(row => {
        if (!cancelled) setRemote({query: remoteQuery, loading: false, row});
      })
      .catch(() => {
        if (!cancelled) setRemote({query: remoteQuery, loading: false, row: null});
      });
    return () => {
      cancelled = true;
    };
  }, [remoteQuery, lookup]);

  const remoteRow = remote !== null && remote.query === remoteQuery ? remote.row : null;
  const remoteLoading = remote !== null && remote.query === remoteQuery && remote.loading;
  const results = useMemo(
    () => (local.length > 0 ? local : remoteRow !== null ? [remoteRow] : []),
    [local, remoteRow],
  );

  useEffect(() => {
    if (trimmed.length < 4 || results.length !== 1) {
      lastAuto.current = null;
      return;
    }
    const row = results[0];
    if (row === undefined) return;
    const key = trimmed.toLowerCase() + '\u0000' + row.oid;
    if (lastAuto.current === key) return;
    lastAuto.current = key;
    onPick(row);
  }, [trimmed, results, onPick]);

  return (
    <Box role="search" aria-label={t('repo.search.region')}>
      <TextInput
        leadingVisual={SearchIcon}
        aria-label={t('repo.search.label')}
        placeholder={t('repo.search.placeholder')}
        value={query}
        onChange={event => {
          setQuery(event.target.value);
        }}
        onKeyDown={event => {
          if (event.key === 'Enter' && results.length > 0) {
            event.preventDefault();
            const row = results[0];
            if (row !== undefined) onPick(row);
          } else if (event.key === 'ArrowDown' && results.length > 0) {
            event.preventDefault();
            firstOption.current?.focus();
          }
        }}
        sx={{width: '100%'}}
      />
      {trimmed.length > 0 && trimmed.length < 4 ? (
        <Text sx={{display: 'block', fontSize: 1, color: 'fg.muted', mt: 1}}>
          {t('repo.search.tooShort')}
        </Text>
      ) : null}
      {remoteLoading ? (
        <Text role="status" sx={{display: 'block', fontSize: 1, color: 'fg.muted', mt: 1}}>
          {t('repo.search.looking')}
        </Text>
      ) : null}
      {trimmed.length >= 4 && results.length === 0 && !remoteLoading ? (
        <Text sx={{display: 'block', fontSize: 1, color: 'fg.muted', mt: 1}}>
          {t('repo.search.none', {query: trimmed})}
        </Text>
      ) : null}
      {lookup !== undefined && trimmed.length >= 4 && results.length === 0 && !isFullOid(trimmed) ? (
        <Text sx={{display: 'block', fontSize: 1, color: 'fg.muted', mt: 1}}>
          {t('repo.search.fullOidHint')}
        </Text>
      ) : null}
      {results.length > 0 ? (
        <Box
          as="ul"
          role="listbox"
          aria-label={t('repo.search.resultsLabel')}
          sx={{listStyle: 'none', m: 0, p: 0, mt: 1, border: 1, borderColor: 'border.default', borderRadius: 2}}
        >
          {results.map((row, index) => (
            <Box
              as="li"
              key={row.oid}
              role="none"
              sx={{borderBottom: '1px solid var(--borderColor-default)', '&:last-child': {borderBottom: 0}}}
            >
              <Button
                role="option"
                aria-selected={false}
                ref={index === 0 ? firstOption : undefined}
                variant="invisible"
                onClick={() => {
                  onPick(row);
                }}
                sx={{
                  width: '100%',
                  justifyContent: 'flex-start',
                  fontWeight: 'normal',
                  fontSize: 1,
                  borderRadius: 0,
                  '&:hover': {bg: 'canvas.subtle'},
                  '&:focus-visible': {
                    outline: '2px solid var(--fgColor-accent)',
                    outlineOffset: '-2px',
                  },
                }}
              >
                <Text sx={{fontWeight: '600'}}>{row.entityType}</Text>
                <Text className="mono" sx={{color: 'fg.muted'}}>
                  {row.oidShort}
                </Text>
                <Box sx={{flexGrow: 1}} />
                <Text sx={{color: 'fg.muted', fontSize: 1}}>{row.layerName}</Text>
              </Button>
            </Box>
          ))}
        </Box>
      ) : null}
      {results.length === 1 && trimmed.length >= 4 ? (
        <Text sx={{display: 'block', fontSize: 1, color: 'fg.muted', mt: 1}}>
          {t('repo.search.picked')}
        </Text>
      ) : null}
    </Box>
  );
}
