'use client';

import { type FormEvent, useEffect, useState } from 'react';
import { Deadline } from './deadline';

interface Invitations {
  invitations: { id: number; email: string; expiresAt: string }[];
  guests: { id: number; email: string; revokedAt: string | null }[];
  canRecover: boolean;
}

export function GuestInvitations() {
  const [data, setData] = useState<Invitations | null>(null);
  const [email, setEmail] = useState('');
  const [pending, setPending] = useState(false);
  const [message, setMessage] = useState('');
  const [revision, setRevision] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    fetch('/api/guest-invitations', { cache: 'no-store', signal: controller.signal }).then(async response => {
      if (!response.ok) throw new Error();
      setData(await response.json());
    }).catch(() => {
      if (!controller.signal.aborted) setMessage('Gästlistan kunde inte hämtas.');
    });
    return () => controller.abort();
  }, [revision]);

  async function save(suffix: string, method: 'POST' | 'DELETE', success: string, body?: object) {
    setPending(true);
    setMessage('');
    try {
      const response = await fetch('/api/guest-invitations' + suffix, {
        method,
        ...(body && { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }),
      });
      if (response.ok) {
        setMessage(success);
        if (!suffix) setEmail('');
      } else {
        const error = await response.json().catch(() => null);
        setMessage(error?.message ?? 'Åtgärden kunde inte genomföras.');
      }
    } catch {
      setMessage('Funding Radar kunde inte nås. Försök igen.');
    } finally {
      setRevision(value => value + 1);
      setPending(false);
    }
  }

  function invite(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    void save('', 'POST', 'Inbjudan skickades.', { email });
  }

  return (
    <section aria-labelledby="admin-guests-heading">
      <div className="section-heading"><h3 id="admin-guests-heading">Gäster</h3></div>
      <form onSubmit={invite}>
        <label htmlFor="invite-email">Gästens e-postadress</label>{' '}
        <input id="invite-email" type="email" required maxLength={256}
          value={email} onChange={event => setEmail(event.target.value)} />{' '}
        <button className="refresh-button" type="submit" disabled={pending}>Bjud in gäst</button>
      </form>
      {message && <p role="status">{message}</p>}
      {data && (
        <>
          <h4>Pågående inbjudningar</h4>
          {data.invitations.length ? <ul>{data.invitations.map(invite => (
            <li key={invite.id}>
              {invite.email} · Gäller till <Deadline value={invite.expiresAt} withTime />{' '}
              <button type="button" disabled={pending} onClick={() => void save(
                `/${invite.id}`, 'DELETE', 'Inbjudan avbröts.')}>Avbryt inbjudan</button>
            </li>
          ))}</ul> : <p>Inga pågående inbjudningar.</p>}
          <h4>Gästkonton</h4>
          {data.guests.length ? <ul>{data.guests.map(guest => (
            <li key={guest.id}>
              {guest.email}{' '}
              {guest.revokedAt ? 'Åtkomst spärrad' : <button type="button" disabled={pending}
                onClick={() => void save(`/accounts/${guest.id}`, 'DELETE', 'Gästkontot spärrades.')}>Spärra åtkomst</button>}{' '}
              {data.canRecover && <button type="button" disabled={pending} onClick={() => {
                if (window.confirm(`Har du verifierat identiteten för ${guest.email} på annat sätt än via e-post? Återställningen avslutar gästens sessioner.`))
                  void save(`/accounts/${guest.id}/recover`, 'POST', 'Återställningslänken skickades.', { identityVerified: true });
              }}>Återställ inloggning</button>}
            </li>
          ))}</ul> : <p>Inga gästkonton.</p>}
        </>
      )}
    </section>
  );
}
