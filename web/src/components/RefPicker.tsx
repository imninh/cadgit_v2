import {useState} from 'react';
import {ArrowSwitchIcon} from '@primer/octicons-react';
import {Box, Button, FormControl, TextInput} from '@primer/react';

import type {Branch} from '../api/client';
import {useT} from '../i18n';
import {buildRange, parseRange} from '../lib/parseRange';

/**
 * Hai ô chọn vế compare (nhánh hoặc hash): nhập tay hoặc chọn từ danh
 * sách nhánh; bấm So sánh thì URL (`?range=`) đổi theo — tải lại trang vẫn
 * đúng vì trang đọc range từ URL.
 */
export function RefPicker({
  branches,
  initialBase,
  initialHead,
  onApply,
}: {
  branches: Branch[];
  initialBase: string;
  initialHead: string;
  onApply: (range: string) => void;
}) {
  const t = useT();
  const [base, setBase] = useState(initialBase);
  const [head, setHead] = useState(initialHead);
  const [error, setError] = useState<string | null>(null);

  function datalistId(side: string): string {
    return `ref-list-${side}`;
  }

  function apply(from: string = base, to: string = head) {
    const parsed = parseRange(`${from}...${to}`);
    if (parsed === null) {
      setError(t('repo.refPicker.invalid'));
      return;
    }
    setError(null);
    onApply(buildRange(parsed.base, parsed.head));
  }

  return (
    <Box>
      <Box sx={{display: 'flex', gap: 2, flexWrap: 'wrap', alignItems: 'flex-end'}}>
        <Box sx={{flexGrow: 1, minWidth: '200px'}}>
          <FormControl>
            <FormControl.Label>{t('repo.refPicker.base')}</FormControl.Label>
            <TextInput
              value={base}
              list={datalistId('base')}
              onChange={e => {
                setBase(e.target.value);
              }}
              block
              placeholder={t('repo.refPicker.basePlaceholder')}
            />
          </FormControl>
        </Box>
        <Box sx={{flexGrow: 1, minWidth: '200px'}}>
          <FormControl>
            <FormControl.Label>{t('repo.refPicker.head')}</FormControl.Label>
            <TextInput
              value={head}
              list={datalistId('head')}
              onChange={e => {
                setHead(e.target.value);
              }}
              block
              placeholder={t('repo.refPicker.headPlaceholder')}
            />
          </FormControl>
        </Box>
        <Button
          variant="primary"
          onClick={() => {
            apply();
          }}
        >
          {t('repo.refPicker.compare')}
        </Button>
        <Button
          leadingVisual={ArrowSwitchIcon}
          onClick={() => {
            apply(head, base);
          }}
        >
          {t('repo.refPicker.swap')}
        </Button>
      </Box>
      <datalist id={datalistId('base')}>
        {branches.map(branch => (
          <option key={branch.name} value={branch.name} />
        ))}
      </datalist>
      <datalist id={datalistId('head')}>
        {branches.map(branch => (
          <option key={branch.name} value={branch.name} />
        ))}
      </datalist>
      {error !== null ? (
        <Box sx={{color: 'danger.fg', fontSize: 1, mt: 1}} role="alert">
          {error}
        </Box>
      ) : null}
    </Box>
  );
}
