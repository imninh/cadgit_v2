import {GitBranchIcon} from '@primer/octicons-react';
import {Box, FormControl, Link, Select, Text} from '@primer/react';
import {Link as RouterLink, useNavigate} from 'react-router-dom';

import type {Branch} from '../api/client';
import {useT} from '../i18n';
import {shortBranchName} from '../lib/modelProjection';

/**
 * Chọn nhánh: hiện nhánh đang chọn, đổi là điều hướng thật tới
 * `/:owner/:repo/tree/:branch` (nhánh mặc định về trang gốc).
 */
export function BranchSelector({
  owner,
  repo,
  branches,
  current,
  defaultBranch,
}: {
  owner: string;
  repo: string;
  branches: Branch[];
  current: string;
  defaultBranch: string;
}) {
  const t = useT();
  const navigate = useNavigate();
  const currentShort = shortBranchName(current);
  const isHash = /^[0-9a-f]{64}$/i.test(current);

  function onChange(name: string) {
    if (name === defaultBranch) {
      navigate(`/${owner}/${repo}`);
    } else {
      navigate(`/${owner}/${repo}/tree/${encodeURIComponent(name)}`);
    }
  }

  return (
    <Box sx={{display: 'flex', alignItems: 'center', gap: 2}}>
      <GitBranchIcon size={16} aria-hidden="true" />
      <FormControl>
        <FormControl.Label visuallyHidden>{t('repo.branch.label')}</FormControl.Label>
        <Select
          aria-label={t('repo.branch.select')}
          value={isHash ? current : currentShort}
          onChange={e => {
            onChange(e.target.value);
          }}
        >
          {isHash ? (
            <Select.Option value={current}>{t('repo.branch.commitOption', {hash: current.slice(0, 8)})}</Select.Option>
          ) : null}
          {branches.map(branch => {
            const short = shortBranchName(branch.name);
            return (
              <Select.Option key={branch.name} value={short}>
                {short}
                {branch.isDefault === true ? t('repo.branch.defaultSuffix') : ''}
              </Select.Option>
            );
          })}
        </Select>
      </FormControl>
      <Text sx={{color: 'fg.muted', fontSize: 1}}>
        <Link as={RouterLink} to={`/${owner}/${repo}/branches`} sx={{color: 'fg.muted'}}>
          {t('repo.branch.count', {count: branches.length})}
        </Link>
      </Text>
    </Box>
  );
}
