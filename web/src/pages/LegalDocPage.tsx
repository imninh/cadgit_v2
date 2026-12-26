import {Box, Heading} from '@primer/react';

import {useT} from '../i18n';

import {renderMarkdown} from '../lib/markdown';
import termsSource from 'legal-terms';
import privacySource from 'legal-privacy';
import termsSourceEn from 'legal-terms-en';
import privacySourceEn from 'legal-privacy-en';

/**
 * Trang văn bản pháp lý (`/terms`, `/privacy`): hiển thị đúng nội dung
 * file `legal/*.md` (bản English: `legal/en/*.md`, theo ngôn ngữ đang chọn) qua render Markdown an toàn (không
 * `dangerouslySetInnerHTML` — xem `lib/markdown.tsx`).
 */
export function LegalDocPage({kind}: {kind: 'terms' | 'privacy'}) {
  const t = useT();
  const english = t.locale === 'en';
  const raw =
    kind === 'terms' ? (english ? termsSourceEn : termsSource) : english ? privacySourceEn : privacySource;
  // Bỏ tiêu đề `# …` đầu file: trang đã có tiêu đề riêng, tránh hiện hai lần.
  const source = raw.replace(/^#\s[^\n]*\n+/, '');
  const title = kind === 'terms' ? t('header.footer.terms') : t('header.footer.privacy');
  return (
    <Box sx={{maxWidth: '720px', mx: 'auto', mt: 4, mb: 6}}>
      <Heading as="h1" sx={{fontSize: 4, mb: 3}}>
        {title}
      </Heading>
      <Box lang={english ? 'en' : 'vi'}>{renderMarkdown(source, kind)}</Box>
    </Box>
  );
}
