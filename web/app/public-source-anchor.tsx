import type { ReactNode } from 'react';
import { publicSourceLink } from './source-links';

export function PublicSourceAnchor({ url, children }: { url: string | null; children: ReactNode }) {
  const href = publicSourceLink(url);
  return href ? <a href={href} target="_blank" rel="noopener noreferrer">{children}</a> : <span>{children}</span>;
}
