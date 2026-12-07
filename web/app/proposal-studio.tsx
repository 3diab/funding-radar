'use client';

import { FormEvent, useEffect, useState } from 'react';

interface Rehearsal {
  call: string;
  callUrl: string;
  ficheUrl: string;
  project: string;
  checks: { label: string; value: string; section: string }[];
  draft: string;
}

export function ProposalStudio() {
  const [access, setAccess] = useState<'loading' | 'locked' | 'unconfigured' | 'open' | 'error'>('loading');
  const [rehearsal, setRehearsal] = useState<Rehearsal | null>(null);
  const [draft, setDraft] = useState('');
  const [message, setMessage] = useState('');
  const [pending, setPending] = useState(false);

  async function load(signal?: AbortSignal) {
    try {
      const response = await fetch('/api/proposal-studio', { cache: 'no-store', signal });
      if (response.status === 401) {
        const info = await response.json().catch(() => null);
        if (!signal?.aborted) setAccess(info?.configured === false ? 'unconfigured' : 'locked');
        return;
      }
      if (!response.ok) throw new Error();
      const study: Rehearsal = await response.json();
      if (signal?.aborted) return;
      setRehearsal(study);
      setDraft(study.draft);
      setAccess('open');
    } catch {
      if (!signal?.aborted) setAccess('error');
    }
  }

  useEffect(() => {
    const controller = new AbortController();
    void load(controller.signal);
    return () => controller.abort();
  }, []);

  async function unlock(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = event.currentTarget;
    const values = new FormData(form);
    setPending(true);
    setMessage('');
    try {
      const response = await fetch('/api/proposal-studio/access', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ username: values.get('username'), password: values.get('password') }),
      });
      if (response.ok) {
        form.reset();
        await load();
      } else {
        setMessage(response.status === 401 ? 'Kontrollera användarnamn och lösenord.'
          : response.status === 429 ? 'För många försök. Vänta en minut.' : 'Inloggningen kunde inte slutföras.');
      }
    } catch {
      setMessage('Inloggningen kunde inte slutföras.');
    } finally {
      setPending(false);
    }
  }

  function download() {
    const file = new Blob([`ÖVNING – EJ FÖR INSÄNDNING\n${rehearsal?.project ?? ''}\n\n${draft}`],
      { type: 'text/plain;charset=utf-8' });
    const url = URL.createObjectURL(file);
    const link = document.createElement('a');
    link.href = url;
    link.download = 'harbour-stories-xr-ovningsutkast.txt';
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }

  return (
    <main className="shell inbox">
      <div className="section-heading"><h2>Förslagsverkstad</h2></div>
      {access === 'loading' && <p role="status">Kontrollerar åtkomst…</p>}
      {access === 'unconfigured' && <p className="notice">Pilotkontot behöver konfigureras av en administratör.</p>}
      {access === 'error' && <p role="alert">Förslagsverkstaden kunde inte öppnas.</p>}
      {access === 'locked' && (
        <form className="notice source-form proposal-login" onSubmit={unlock}>
          <label>Användarnamn<input name="username" autoComplete="username" required maxLength={120} /></label>
          <label>Lösenord<input name="password" type="password" autoComplete="current-password" required maxLength={256} /></label>
          <button type="submit" className="refresh-button" disabled={pending}>{pending ? 'Loggar in…' : 'Logga in'}</button>
          {message && <p role="alert">{message}</p>}
        </form>
      )}
      {access === 'open' && rehearsal && (
        <>
          <section className="notice">
            <h3>{rehearsal.project}</h3>
            <p><strong>Övning – ej för insändning</strong></p>
            <p><a href={rehearsal.callUrl} target="_blank" rel="noopener noreferrer">{rehearsal.call}</a></p>
            <h4>Bedömning av utlysningen</h4>
            <dl>
              {rehearsal.checks.map(check => <div key={check.label}>
                <dt><strong>{check.label}</strong></dt>
                <dd>{check.value} <a href={rehearsal.ficheUrl} target="_blank" rel="noopener noreferrer">{check.section}</a></dd>
              </div>)}
            </dl>
          </section>
          <section className="notice proposal-draft">
            <h3><label htmlFor="proposal-draft">Övningsutkast</label></h3>
            <textarea id="proposal-draft" value={draft} onChange={event => setDraft(event.target.value)} rows={8} />
            <p>Hämta utkastet för att behålla dina ändringar när du lämnar fliken.</p>
            <button type="button" className="refresh-button" onClick={download}>Hämta övningsutkast</button>
          </section>
        </>
      )}
    </main>
  );
}
