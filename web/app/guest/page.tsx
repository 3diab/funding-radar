'use client';

import Link from 'next/link';
import { useEffect, useState } from 'react';
import { Deadline } from '../deadline';

interface PublicCall {
  id: number;
  title: string;
  sourceName: string;
  sourceUrl: string;
  deadline: string | null;
  deadlineDateOnly: boolean;
}

export default function GuestPage() {
  const [calls, setCalls] = useState<PublicCall[] | null>(null);
  const [status, setStatus] = useState<'loading' | 'locked' | 'open' | 'error'>('loading');
  const [logoutError, setLogoutError] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    async function load() {
      try {
        const response = await fetch('/api/guest/opportunities', { cache: 'no-store', signal: controller.signal });
        if (response.status === 401) {
          setStatus('locked');
          return;
        }
        if (!response.ok) throw new Error();
        setCalls(await response.json());
        setStatus('open');
      } catch {
        if (!controller.signal.aborted) setStatus('error');
      }
    }
    void load();
    return () => controller.abort();
  }, []);

  async function logout() {
    setLogoutError(false);
    try {
      const response = await fetch('/api/guest', { method: 'DELETE' });
      if (!response.ok && response.status !== 401) throw new Error();
      setCalls(null);
      setStatus('locked');
    } catch {
      setLogoutError(true);
    }
  }

  return (
    <main className="shell inbox">
      <h1>Funding Radar · Gäst</h1>
      {status === 'loading' && <p role="status">Kontrollerar gäståtkomst…</p>}
      {status === 'locked' && <p>Gäståtkomst kräver en inbjudan och en aktiv gästsession.</p>}
      {status === 'error' && <p role="alert">Utlysningarna kunde inte hämtas. Ladda om sidan och försök igen.</p>}
      {status === 'open' && (
        <>
          <button type="button" className="refresh-button" onClick={() => void logout()}>Logga ut som gäst</button>
          {logoutError && <p role="alert">Det gick inte att logga ut. Försök igen.</p>}
          <h2>Öppna utlysningar</h2>
          {calls?.length ? (
            <ul>
              {calls.map(call => (
                <li key={call.id}>
                  <a href={call.sourceUrl}>{call.title}</a>
                  <div>{call.sourceName} · Sista ansökningsdag <Deadline value={call.deadline} withTime={!call.deadlineDateOnly} /></div>
                </li>
              ))}
            </ul>
          ) : <p>Det finns inga öppna utlysningar för gäster just nu.</p>}
        </>
      )}
      <p><Link href="/">Till företagets inloggning</Link></p>
    </main>
  );
}
