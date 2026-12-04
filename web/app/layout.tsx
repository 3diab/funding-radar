import type { Metadata } from 'next';
import localFont from 'next/font/local';
import './globals.css';

export const metadata: Metadata = {
  title: 'Funding Radar | 3D Interactive',
  description: 'Bevakning av utlysningar inom forskning och innovation.',
};

const albertSans = localFont({
  src: './fonts/AlbertSans.ttf',
  display: 'swap',
  weight: '100 900',
  fallback: ['Arial'],
});

export default function RootLayout({ children }: { children: React.ReactNode }) {
  return (
    <html lang="sv">
      <body className={albertSans.className}>{children}</body>
    </html>
  );
}
