'use client';

import { type ReactNode, useRef, useState } from 'react';
import Markdown from 'react-markdown';
import remarkGfm from 'remark-gfm';
import { publicSourceLink } from './source-links';

export async function copyProposalContent(html: string, text: string) {
  if (typeof ClipboardItem !== 'undefined' && navigator.clipboard?.write) {
    try {
      await navigator.clipboard.write([new ClipboardItem({
        'text/html': new Blob([html], { type: 'text/html' }),
        'text/plain': new Blob([text], { type: 'text/plain' }),
      })]);
      return;
    } catch {
      // Older browsers may allow text writes even if writing HTML fails.
    }
  }
  await navigator.clipboard.writeText(text);
}

export function ProposalText({ text, actions }: { text: string; actions?: ReactNode }) {
  const content = useRef<HTMLDivElement>(null);
  const [copy, setCopy] = useState<{ text: string; copied: boolean }>();

  async function copyText() {
    try {
      if (!content.current) return;
      await copyProposalContent(content.current.innerHTML, text);
      setCopy({ text, copied: true });
    } catch {
      setCopy({ text, copied: false });
    }
  }

  return (
    <>
      <div className="proposal-prose" ref={content}>
        <Markdown skipHtml disallowedElements={['img']} remarkPlugins={[remarkGfm]} components={{
          a: ({ href, children, title }) => {
            const link = href?.startsWith('//') ? publicSourceLink(`https:${href}`)
              : /^https?:/i.test(href ?? '') ? publicSourceLink(href) : href;
            return link ? <a href={link} title={title}>{children}</a> : <>{children}</>;
          },
        }}>{text}</Markdown>
      </div>
      <div className="proposal-text-actions">
        <button type="button" className="proposal-action" onClick={() => void copyText()}>
          {copy?.text === text && copy.copied ? 'Kopierat' : 'Kopiera'}
        </button>
        {actions}
        {copy?.text === text && !copy.copied && <span role="status">Markera texten för att kopiera den.</span>}
      </div>
    </>
  );
}
