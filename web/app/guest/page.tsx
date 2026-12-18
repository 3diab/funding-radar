'use client';

import Link from 'next/link';
import { useEffect, useRef, useState } from 'react';
import { Deadline } from '../deadline';
import { GuestSignIn } from './guest-sign-in';
import { GuestDraft, type GuestDraftTarget } from './guest-draft';

interface PublicCall extends GuestDraftTarget {
  deadline: string | null;
  deadlineDateOnly: boolean;
}

interface SavedDraft extends Omit<GuestDraftTarget, 'id'> {
  opportunityId: number;
}

export default function GuestPage() {
  const [calls, setCalls] = useState<PublicCall[] | null>(null);
  const [status, setStatus] = useState<'loading' | 'locked' | 'open' | 'disabled' | 'error'>('loading');
  const [saved, setSaved] = useState<SavedDraft[] | null>(null);
  const [savedError, setSavedError] = useState(false);
  const [selected, setSelected] = useState<{ call: GuestDraftTarget; canStart: boolean } | null>(null);
  const [logoutError, setLogoutError] = useState(false);
  const [sessionRevision, setSessionRevision] = useState(0);
  const invitation = useRef<string | null>(null);

  useEffect(() => {
    if (invitation.current === null) {
      invitation.current = window.location.hash.slice(1);
      if (invitation.current)
        window.history.replaceState(window.history.state, '', window.location.pathname + window.location.search);
    }
    const controller = new AbortController();
    async function load() {
      try {
        const response = await fetch('/api/guest/opportunities', { cache: 'no-store', signal: controller.signal });
        if (response.status === 404) {
          setStatus('disabled');
          return;
        }
        if (response.status === 401 || (sessionRevision === 0 && invitation.current)) {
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
  }, [sessionRevision]);

  useEffect(() => {
    if (status !== 'open' || selected) return;
    const request = new AbortController();
    setSavedError(false);
    fetch('/api/guest/drafts', { cache: 'no-store', signal: request.signal })
      .then(async response => {
        if (!response.ok) throw new Error();
        const drafts = await response.json() as SavedDraft[];
        if (!request.signal.aborted) setSaved(drafts);
      })
      .catch(() => { if (!request.signal.aborted) setSavedError(true); });
    return () => request.abort();
  }, [status, selected]);

  async function logout() {
    setLogoutError(false);
    try {
      const response = await fetch('/api/guest', { method: 'DELETE' });
      if (!response.ok && response.status !== 401) throw new Error();
      setCalls(null);
      setSaved(null);
      setStatus('locked');
    } catch {
      setLogoutError(true);
    }
  }

  return (
    <main className="shell inbox">
      <h1>Funding Radar · Gäst</h1>
      {status === 'loading' && <p role="status">Kontrollerar gäståtkomst…</p>}
      {status === 'locked' && <GuestSignIn initialInvitation={invitation.current ?? ''} onSignedIn={() => {
        invitation.current = '';
        setStatus('loading');
        setSessionRevision(revision => revision + 1);
      }} />}
      {status === 'error' && <p role="alert">Utlysningarna kunde inte hämtas. Ladda om sidan och försök igen.</p>}
      {status === 'disabled' && <p>Gäståtkomst är inte tillgänglig just nu.</p>}
      {status === 'open' && selected && <GuestDraft key={selected.call.id} call={selected.call}
        canStart={selected.canStart} onClose={() => setSelected(null)} />}
      {status === 'open' && !selected && (
        <>
          <button type="button" className="refresh-button" onClick={() => void logout()}>Logga ut som gäst</button>
          {logoutError && <p role="alert">Det gick inte att logga ut. Försök igen.</p>}
          <h2>Sparade utkast</h2>
          {savedError ? <p role="alert">Sparade utkast kunde inte hämtas.</p>
            : !saved ? <p role="status">Hämtar sparade utkast…</p>
            : saved.length ? <ul>{saved.map(({ opportunityId, ...draft }) => (
              <li key={opportunityId}>
                <button type="button" className="proposal-action" onClick={() => setSelected({
                  call: { ...draft, id: opportunityId }, canStart: false,
                })}>{draft.title}</button>
              </li>
            ))}</ul> : <p>Du har inga sparade utkast.</p>}
          <h2>Öppna utlysningar</h2>
          {calls?.length ? (
            <ul>
              {calls.map(call => (
                <li key={call.id}>
                  <a href={call.sourceUrl}>{call.title}</a>
                  <div>{call.sourceName} · Sista ansökningsdag <Deadline value={call.deadline} withTime={!call.deadlineDateOnly} /></div>
                  <button type="button" className="proposal-action"
                    onClick={() => setSelected({ call, canStart: true })}>Skriv förslag</button>
                </li>
              ))}
            </ul>
          ) : <p>Det finns inga öppna utlysningar för gäster just nu.</p>}
        </>
      )}
      {!selected && <p><Link href="/">Till företagets inloggning</Link></p>}
    </main>
  );
}
