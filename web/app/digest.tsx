'use client';

import { FormEvent, useEffect, useState } from 'react';

interface Recipient { id: number; email: string }
interface DigestSettings { configured: boolean; nextSend: string; recipients: Recipient[] }

async function loadDigest(signal?: AbortSignal): Promise<DigestSettings> {
  const response = await fetch('/api/digest', { cache: 'no-store', signal });
  if (!response.ok) throw new Error('Mottagarlistan kunde inte hämtas.');
  return response.json();
}

export function Digest() {
  const [settings, setSettings] = useState<DigestSettings | null>(null);
  const [email, setEmail] = useState('');
  const [pending, setPending] = useState(false);
  const [sending, setSending] = useState(false);
  const [message, setMessage] = useState('');

  useEffect(() => {
    const controller = new AbortController();
    loadDigest(controller.signal).then(setSettings).catch(() => {
      if (!controller.signal.aborted) setMessage('Mottagarlistan kunde inte hämtas.');
    });
    return () => controller.abort();
  }, []);

  async function save(method: 'POST' | 'DELETE', id?: number) {
    setPending(true);
    setMessage('');
    try {
      const response = await fetch(id == null ? '/api/digest' : '/api/digest/' + id, {
        method,
        ...(method === 'POST' ? {
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ email }),
        } : {}),
      });
      if (!response.ok) {
        const error = await response.json().catch(() => null);
        throw new Error(error?.message ?? 'Mottagarlistan kunde inte uppdateras.');
      }
      setSettings(await loadDigest());
      if (method === 'POST') setEmail('');
      setMessage(method === 'POST' ? 'Mottagaren har lagts till.' : 'Mottagaren har tagits bort.');
    } catch (error) {
      setMessage(error instanceof Error ? error.message : 'Mottagarlistan kunde inte uppdateras.');
    } finally { setPending(false); }
  }

  async function sendTest() {
    setSending(true);
    setMessage('');
    try {
      const response = await fetch('/api/digest/send', { method: 'POST' });
      const data = await response.json().catch(() => null);
      if (!response.ok) throw new Error(data?.message ?? 'Testutskicket kunde inte skickas.');
      setMessage(data.message ?? 'Testutskick skickat!');
    } catch (error) {
      setMessage(error instanceof Error ? error.message : 'Testutskick misslyckades.');
    } finally { setSending(false); }
  }

  function add(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    void save('POST');
  }

  return (
    <section aria-labelledby="admin-digest-heading">
      <div className="section-heading"><h3 id="admin-digest-heading">Veckomejl</h3></div>
      <p>Nya utlysningar sammanfattas varje söndag kl. 20.00 svensk tid.</p>
      {settings && (settings.configured
        ? <p>Nästa utskick: {new Intl.DateTimeFormat('sv-SE', {
            dateStyle: 'long', timeStyle: 'short', timeZone: 'Europe/Stockholm',
          }).format(new Date(settings.nextSend))}.</p>
        : <p className="notice">Utskicken väntar på att en avsändare konfigureras. Mottagare kan sparas redan nu.</p>)}
      {settings?.configured && (
        <button className="refresh-button" disabled={sending || !settings?.recipients?.length}
          onClick={sendTest}>
          {sending ? 'Skickar...' : 'Testutskick'}
        </button>
      )}
      <form className="notice single-field-form" onSubmit={add}>
        <label>E-postadress<input type="email" value={email} onChange={event => setEmail(event.target.value)}
          maxLength={254} required /></label>
        <button type="submit" className="refresh-button" disabled={pending}>Lägg till mottagare</button>
      </form>
      <p className="refresh-message" role="status">{message}</p>
      {settings?.recipients.length === 0 && <p>Inga mottagare har lagts till.</p>}
      {settings && settings.recipients.length > 0 && (
        <ul className="notice source-list">
          {settings.recipients.map(recipient => (
            <li key={recipient.id}>
              <span className="recipient-address">{recipient.email}</span>
              <button type="button" className="refresh-button" disabled={pending}
                aria-label={'Ta bort ' + recipient.email} onClick={() => save('DELETE', recipient.id)}>Ta bort</button>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
