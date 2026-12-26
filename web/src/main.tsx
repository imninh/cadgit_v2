import React from 'react';
import {createRoot} from 'react-dom/client';
import {QueryClient, QueryClientProvider} from '@tanstack/react-query';

import {App} from './App';
import {LocaleProvider} from './i18n';
import {ColorModeProvider} from './theme/ColorMode';
import '@primer/primitives/dist/css/functional/themes/light.css';
import '@primer/primitives/dist/css/functional/themes/dark.css';
import './index.css';

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      // Dữ liệu thật từ server: không thử lại lỗi 4xx, stale sau 30 giây.
      retry: (count, error) => {
        if (typeof error === 'object' && error !== null && 'status' in error) {
          const status = (error as {status: unknown}).status;
          if (typeof status === 'number' && status >= 400 && status < 500) return false;
        }
        return count < 2;
      },
      staleTime: 30_000,
    },
  },
});

const rootElement = document.getElementById('root');
if (rootElement === null) throw new Error('Thiếu phần tử #root trong index.html.');
createRoot(rootElement).render(
  <React.StrictMode>
    <QueryClientProvider client={queryClient}>
      <LocaleProvider>
        <ColorModeProvider>
          <App />
        </ColorModeProvider>
      </LocaleProvider>
    </QueryClientProvider>
  </React.StrictMode>,
);
