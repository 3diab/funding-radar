'use client';

import { FormEvent, ReactNode, useEffect, useState } from 'react';

export function AccessGate({ children }: { children: (lock: () => void) => ReactNode }) {
  const [access, setAccess] = useState<'loading' | 'locked' | 'open'>('loading');
  const [password, setPassword] = useState('');
  const [message, setMessage] = useState('');
  const [pending, setPending] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    fetch('/api/access', { cache: 'no-store', signal: controller.signal }).then(response => {
      setAccess(response.ok ? 'open' : 'locked');
    }).catch(() => {
      if (!controller.signal.aborted) setAccess('locked');
    });
    return () => controller.abort();
  }, []);

  async function unlock(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setPending(true);
    setMessage('');
    try {
      const response = await fetch('/api/access', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ password }),
      });
      if (response.ok) {
        setPassword('');
        setAccess('open');
      } else {
        setMessage(response.status === 401 ? 'Lösenordet stämmer inte.'
          : response.status === 429 ? 'För många försök. Vänta en minut och försök igen.'
            : 'Funding Radar kunde inte öppnas. Försök igen.');
      }
    } catch {
      setMessage('Funding Radar kunde inte öppnas. Försök igen.');
    } finally {
      setPending(false);
    }
  }

  async function lock() {
    try {
      const response = await fetch('/api/access', { method: 'DELETE' });
      if (response.ok || response.status === 401) {
        setMessage('');
        setAccess('locked');
      } else {
        setMessage('Det gick inte att låsa Funding Radar. Försök igen.');
      }
    } catch {
      setMessage('Det gick inte att låsa Funding Radar. Försök igen.');
    }
  }

  if (access === 'open') return <>{children(lock)}{message && <p role="alert" className="shell">{message}</p>}</>;

  return (
    <main className="access-page">
      <section className="access-card">
        <span className="company-symbol">
          {/* eslint-disable-next-line @next/next/no-img-element */}
          <img src="/3di-logo-symbol-grafit.svg" alt="3D Interactive" width="34" height="23" />
        </span>
        <h1>Funding Radar<span className="brand-dot" aria-hidden="true" /></h1>
        {access === 'loading' ? <p role="status">Kontrollerar åtkomst…</p> : (
          <form onSubmit={unlock}>
            <label htmlFor="radar-password">Gemensamt lösenord</label>
            <input id="radar-password" type="password" autoComplete="current-password"
              value={password} onChange={event => setPassword(event.target.value)} maxLength={256} required />
            <button type="submit" disabled={pending}>{pending ? 'Öppnar…' : 'Öppna Funding Radar'}</button>
            {message && <p role="alert">{message}</p>}
          </form>
        )}
      </section>
    </main>
  );
}
