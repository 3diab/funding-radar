'use client';

import { type FormEvent, useEffect, useState } from 'react';
import QRCode from 'qrcode';

type Challenge = { token: string; secret?: string; otpauth?: string };

export function GuestSignIn({ initialInvitation, onSignedIn }: { initialInvitation: string; onSignedIn: () => void }) {
  const [invitation, setInvitation] = useState(/^[A-Za-z0-9_-]{43}$/.test(initialInvitation) ? initialInvitation : '');
  const [challenge, setChallenge] = useState<Challenge | null>(null);
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [code, setCode] = useState('');
  const [qr, setQr] = useState('');
  const [message, setMessage] = useState(initialInvitation && !invitation ? 'Inbjudningslänken är ogiltig.' : '');
  const [pending, setPending] = useState(false);

  useEffect(() => {
    if (!challenge?.otpauth) return;
    let active = true;
    QRCode.toDataURL(challenge.otpauth, { width: 220, margin: 1 })
      .then(value => { if (active) setQr(value); })
      .catch(() => { if (active) setQr(''); });
    return () => { active = false; };
  }, [challenge]);

  function reset() {
    setInvitation('');
    setChallenge(null);
    setPassword('');
    setShowPassword(false);
    setCode('');
    setQr('');
    setMessage('');
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setPending(true);
    setMessage('');
    const action = invitation ? 'accept' : challenge?.secret ? 'enroll' : challenge ? 'totp' : 'login';
    const body = invitation ? { token: invitation }
      : challenge ? { token: challenge.token, code, ...(challenge.secret ? { password } : {}) }
      : { email, password };
    try {
      const response = await fetch(`/api/guest/auth/${action}`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body),
      });
      if (response.status === 204) {
        reset();
        onSignedIn();
      } else if (response.ok) {
        setChallenge(await response.json());
        setInvitation('');
        setPassword('');
        setShowPassword(false);
        setCode('');
      } else {
        const error = await response.json().catch(() => null);
        setMessage(error?.message ?? (response.status === 429
          ? 'För många försök. Vänta en minut och försök igen.'
          : 'Gästinloggningen misslyckades.'));
      }
    } catch {
      setMessage('Funding Radar kunde inte nås. Försök igen.');
    } finally {
      setPending(false);
    }
  }

  return (
    <section className="access-card">
      <h2>{invitation || challenge?.secret ? 'Skapa gästinloggning' : 'Logga in som gäst'}</h2>
      <form onSubmit={submit}>
        {invitation ? <p>Acceptera inbjudan och ställ in din autentiseringsapp.</p> : (
          <>
            {!challenge && (
              <>
                <label htmlFor="guest-email">E-post</label>
                <input id="guest-email" type="email" autoComplete="username" required maxLength={256}
                  value={email} onChange={event => setEmail(event.target.value)} />
              </>
            )}
            {(!challenge || challenge.secret) && (
              <>
                <label htmlFor="guest-password">Lösenord</label>
                <div className="guest-password">
                  <input id="guest-password" type={showPassword ? 'text' : 'password'}
                    autoComplete={challenge ? 'new-password' : 'current-password'}
                    required minLength={challenge ? 12 : undefined} maxLength={256}
                    value={password} onChange={event => setPassword(event.target.value)} />
                  <button type="button" aria-controls="guest-password" onClick={() => setShowPassword(!showPassword)}>
                    {showPassword ? 'Dölj lösenord' : 'Visa lösenord'}
                  </button>
                </div>
              </>
            )}
            {challenge?.secret && (
              <>
                <p className="access-hint">Skanna QR-koden eller ange inställningsnyckeln i din autentiseringsapp.</p>
                {qr && (
                  /* eslint-disable-next-line @next/next/no-img-element */
                  <img className="access-qr" width="200" height="200" src={qr} alt="QR-kod för autentiseringsappen" />
                )}
                <p className="access-secret">{challenge.secret}</p>
              </>
            )}
            {challenge && (
              <>
                <label htmlFor="guest-code">Kod från autentiseringsappen</label>
                <input id="guest-code" inputMode="numeric" autoComplete="one-time-code" pattern="[0-9]{6}"
                  maxLength={6} required value={code} onChange={event => setCode(event.target.value)} />
              </>
            )}
          </>
        )}
        <button type="submit" disabled={pending}>
          {invitation ? 'Acceptera inbjudan' : challenge ? 'Verifiera och logga in' : 'Fortsätt'}
        </button>
        {(invitation || challenge) && <button type="button" disabled={pending} onClick={reset}>Börja om</button>}
        {message && <p role="alert">{message}</p>}
      </form>
    </section>
  );
}
