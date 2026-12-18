'use client';

import Link from 'next/link';
import { useEffect, useRef, useState } from 'react';
import { Portal } from '../portal';
import { GuestSignIn } from './guest-sign-in';

export default function GuestPage() {
  const [status, setStatus] = useState<'loading' | 'locked' | 'open' | 'disabled' | 'error'>('loading');
  const [logoutError, setLogoutError] = useState(false);
  const [sessionRevision, setSessionRevision] = useState(0);
  const invitation = useRef<string | null>(null);

  useEffect(() => {
    if (invitation.current === null) {
      invitation.current = window.location.hash.slice(1);
      if (invitation.current)
        window.history.replaceState(window.history.state, '', window.location.pathname + window.location.search);
    }
    const request = new AbortController();
    fetch('/api/guest', { cache: 'no-store', signal: request.signal }).then(response => {
      if (request.signal.aborted) return;
      if (response.status === 404) setStatus('disabled');
      else if (response.status === 401 || (response.ok && invitation.current)) setStatus('locked');
      else setStatus(response.ok ? 'open' : 'error');
    }).catch(() => { if (!request.signal.aborted) setStatus('error'); });
    return () => request.abort();
  }, [sessionRevision]);

  async function logout() {
    setLogoutError(false);
    try {
      const response = await fetch('/api/guest', { method: 'DELETE' });
      if (response.status === 404) setStatus('disabled');
      else if (response.ok || response.status === 401) setStatus('locked');
      else throw new Error();
    } catch {
      setLogoutError(true);
    }
  }

  if (status === 'open') return <>
    <Portal guest lock={() => void logout()} />
    {logoutError && <p className="shell" role="alert">Det gick inte att logga ut. Försök igen.</p>}
  </>;

  return (
    <main className="shell inbox">
      <h1>Funding Radar · Gäst</h1>
      {status === 'loading' && <p role="status">Kontrollerar gäståtkomst…</p>}
      {status === 'locked' && <GuestSignIn initialInvitation={invitation.current ?? ''} onSignedIn={() => {
        invitation.current = '';
        setStatus('loading');
        setSessionRevision(revision => revision + 1);
      }} />}
      {status === 'disabled' && <p>Gäståtkomst är inte tillgänglig just nu.</p>}
      {status === 'error' && <p role="alert">Gäståtkomsten kunde inte kontrolleras. Ladda om sidan och försök igen.</p>}
      <p><Link href="/">Till företagets inloggning</Link></p>
    </main>
  );
}
