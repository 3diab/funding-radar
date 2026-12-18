'use client';

import { FormEvent, ReactNode, useEffect, useState } from 'react';
import Link from 'next/link';
import QRCode from 'qrcode';

type Session = { accessToken: string; secret?: string; otpauth?: string };

export function AccessGate({ children }: { children: (lock: () => void, guestsEnabled: boolean) => ReactNode }) {
  const [access, setAccess] = useState<'loading' | 'locked' | 'open'>('loading');
  const [guestsEnabled, setGuestsEnabled] = useState(false);
  const [step, setStep] = useState<'credentials' | 'totp' | 'enroll'>('credentials');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [session, setSession] = useState<Session | null>(null);
  const [qr, setQr] = useState<string | null>(null);
  const [message, setMessage] = useState('');
  const [pending, setPending] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    fetch('/api/access', { cache: 'no-store', signal: controller.signal }).then(response => {
      setGuestsEnabled(response.headers.get('X-FundingRadar-Guests') === 'true');
      setAccess(response.ok ? 'open' : 'locked');
    }).catch(() => {
      if (!controller.signal.aborted) setAccess('locked');
    });
    return () => controller.abort();
  }, []);

  useEffect(() => {
    if (step !== 'enroll' || !session?.otpauth) return;
    let live = true;
    QRCode.toDataURL(session.otpauth, { width: 220, margin: 1 }).then(url => {
      if (live) setQr(url);
    }).catch(() => { if (live) setQr(null); });
    return () => { live = false; };
  }, [step, session]);

  async function login(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setPending(true);
    setMessage('');
    try {
      const response = await fetch('/api/access/login', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email, password }),
      });
      if (response.ok) {
        const body = await response.json() as { status?: string; accessToken?: string; secret?: string; otpauth?: string; message?: string };
        setPassword('');
        setSession({ accessToken: body.accessToken ?? '', secret: body.secret, otpauth: body.otpauth });
        setStep(body.status === 'enroll' ? 'enroll' : 'totp');
        setMessage(body.message ?? '');
      } else {
        setMessage(await failureMessage(response));
      }
    } catch {
      setMessage('Funding Radar kunde inte nås. Försök igen.');
    } finally {
      setPending(false);
    }
  }

  async function submitCode(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setPending(true);
    setMessage('');
    try {
      const response = await fetch(step === 'enroll' ? '/api/access/enroll' : '/api/access/totp', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(step === 'enroll'
          ? { accessToken: session?.accessToken, secret: session?.secret, code }
          : { accessToken: session?.accessToken, code }),
      });
      if (response.ok) {
        setCode('');
        setSession(null);
        setStep('credentials');
        setGuestsEnabled(response.headers.get('X-FundingRadar-Guests') === 'true');
        setAccess('open');
      } else {
        setMessage(await failureMessage(response));
      }
    } catch {
      setMessage('Funding Radar kunde inte nås. Försök igen.');
    } finally {
      setPending(false);
    }
  }

  async function lock() {
    try {
      const response = await fetch('/api/access', { method: 'DELETE' });
      if (response.ok || response.status === 401) {
        setMessage('');
        setSession(null);
        setStep('credentials');
        setAccess('locked');
      } else {
        setMessage('Det gick inte att låsa Funding Radar. Försök igen.');
      }
    } catch {
      setMessage('Det gick inte att låsa Funding Radar. Försök igen.');
    }
  }

  if (access === 'open') return <>{children(lock, guestsEnabled)}{message && <p role="alert" className="shell">{message}</p>}</>;

  return (
    <main className="access-page">
      <section className="access-card">
        <span className="company-symbol">
          {/* eslint-disable-next-line @next/next/no-img-element */}
          <img src="/3di-logo-symbol-grafit.svg" alt="3D Interactive" width="34" height="23" />
        </span>
        <h1>Funding Radar<span className="brand-dot" aria-hidden="true" /></h1>
        {access === 'loading' ? <p role="status">Kontrollerar åtkomst…</p> : step === 'credentials' ? (
          <form onSubmit={login}>
            <label htmlFor="radar-email">E-post</label>
            <input id="radar-email" type="email" autoComplete="username" dir="auto"
              value={email} onChange={event => setEmail(event.target.value)} maxLength={256} required />
            <label htmlFor="radar-password">Lösenord</label>
            <input id="radar-password" type="password" autoComplete="current-password"
              value={password} onChange={event => setPassword(event.target.value)} maxLength={256} required />
            <button type="submit" disabled={pending}>{pending ? 'Loggar in…' : 'Logga in'}</button>
            <p className="access-hint">Samma inloggning som Projektplanering.</p>
            <Link href="/guest">Gäståtkomst</Link>
            {message && <p role="alert">{message}</p>}
          </form>
        ) : step === 'enroll' ? (
          <form onSubmit={submitCode}>
            <p className="access-hint">Lägg till Funding Radar i din autentiseringsapp (t.ex. Google Authenticator eller 1Password) och skriv koden.</p>
            {qr && (
              /* eslint-disable-next-line @next/next/no-img-element */
              <img src={qr} alt="QR-kod för autentiseringsappen" className="access-qr" width="200" height="200" />
            )}
            {session?.secret && <p className="access-secret">{session.secret}</p>}
            <label htmlFor="radar-code">Kod</label>
            <input id="radar-code" type="text" inputMode="numeric" autoComplete="one-time-code"
              pattern="[0-9]{6}" maxLength={6} value={code} onChange={event => setCode(event.target.value)} required />
            <button type="submit" disabled={pending || code.length !== 6}>{pending ? 'Verifierar…' : 'Aktivera'}</button>
            {message && <p role="alert">{message}</p>}
          </form>
        ) : (
          <form onSubmit={submitCode}>
            <p className="access-hint">Ange sexsiffrig kod från autentiseringsappen.</p>
            <label htmlFor="radar-code">Kod</label>
            <input id="radar-code" type="text" inputMode="numeric" autoComplete="one-time-code"
              pattern="[0-9]{6}" maxLength={6} value={code} onChange={event => setCode(event.target.value)} required />
            <button type="submit" disabled={pending || code.length !== 6}>{pending ? 'Öppnar…' : 'Öppna Funding Radar'}</button>
            {message && <p role="alert">{message}</p>}
          </form>
        )}
      </section>
    </main>
  );
}

async function failureMessage(response: Response) {
  try {
    const body = await response.json() as { message?: string };
    if (body.message) return body.message;
  } catch {
    // The server answers with plain status codes on some paths; fall back below.
  }
  return response.status === 429 ? 'För många försök. Vänta en minut och försök igen.'
    : 'Inloggningen misslyckades. Försök igen.';
}
