import type { Metadata } from 'next'
import { Inter } from 'next/font/google'
import './globals.css'

export const metadata: Metadata = {
  title: 'Funding Radar',
  description: 'Hitta nästa steg för din forskning',
}

export interface Opportunity {
  id: number;
  title: string;
  description: string;
  sourceName: string;
  deadline: string;
  matchScore: number;
  status: string;
}

const inter = Inter({ subsets: ['latin'] })

export default function RootLayout({
  children,
}: {
  children: React.ReactNode
}) {
  return (
    <html lang="sv">
      <body className={inter.className}>{children}</body>
    </html>
  )
}
