import { FormEvent, useEffect, useRef, useState } from 'react';

// Entry point for calls the automatic sources missed: paste a link (the server
// reads the page text and prefills the description) or fill the fields by hand.
// The created call behaves exactly like a discovered one in the studio.
export function ManualCallDialog({ onCreated, onClose }: { onCreated: (id: number) => void; onClose: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [mode, setMode] = useState<'link' | 'manual'>('link');
  const [url, setUrl] = useState('');
  const [title, setTitle] = useState('');
  const [description, setDescription] = useState('');
  const [deadline, setDeadline] = useState('');
  const [eligibility, setEligibility] = useState('');
  const [scope, setScope] = useState('');
  const [fundingNote, setFundingNote] = useState('');
  const [collabFormat, setCollabFormat] = useState('');
  const [collabDetail, setCollabDetail] = useState('');
  const [message, setMessage] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(() => { dialog.current?.showModal(); }, []);

  async function prefill() {
    setBusy(true);
    setMessage('');
    try {
      const response = await fetch('/api/opportunities/prefill', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ url }),
      });
      const result = await response.json().catch(() => null);
      if (!response.ok) {
        setMessage(result?.message || 'Länken kunde inte läsas. Fyll i fälten själv.');
        return;
      }
      if (result?.text) setDescription(current => current || result.text);
      else setMessage(result?.error
        ? `Länken kunde inte läsas (${result.error}). Fyll i fälten själv.`
        : 'Länken innehöll ingen läsbar text. Fyll i fälten själv.');
    } catch {
      setMessage('Länken kunde inte läsas. Fyll i fälten själv.');
    } finally {
      setBusy(false);
    }
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true);
    setMessage('');
    try {
      const response = await fetch('/api/opportunities', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          url: mode === 'link' && url.trim() ? url.trim() : undefined,
          title: title.trim(),
          description: description.trim() || undefined,
          deadline: deadline || undefined,
          eligibility: eligibility.trim() || undefined,
          scope: scope.trim() || undefined,
          fundingNote: fundingNote.trim() || undefined,
          collaborationFormat: collabFormat || undefined,
          collaborationDetail: collabDetail.trim() || undefined,
        }),
      });
      const result = await response.json().catch(() => null);
      if (!response.ok || typeof result?.id !== 'number') {
        setMessage(result?.message || 'Utlysningen kunde inte sparas. Försök igen.');
        return;
      }
      onCreated(result.id);
    } catch {
      setMessage('Utlysningen kunde inte sparas. Försök igen.');
    } finally {
      setBusy(false);
    }
  }

  return (
    <dialog ref={dialog} className="opportunity-details manual-call" aria-labelledby="manual-call-title" onClose={onClose}>
      <header className="details-heading">
        <span className="details-source">Manuellt</span>
        <button type="button" className="details-close" onClick={() => dialog.current?.close()}>Stäng</button>
        <h2 id="manual-call-title">Lägg till utlysning</h2>
      </header>
      <form className="details-body manual-call-form" onSubmit={submit}>
        <div className="manual-call-modes" role="tablist" aria-label="Sätt">
          <button type="button" role="tab" aria-selected={mode === 'link'}
            className={mode === 'link' ? 'manual-call-mode active' : 'manual-call-mode'}
            onClick={() => setMode('link')}>Från länk</button>
          <button type="button" role="tab" aria-selected={mode === 'manual'}
            className={mode === 'manual' ? 'manual-call-mode active' : 'manual-call-mode'}
            onClick={() => setMode('manual')}>Fri text</button>
        </div>
        {mode === 'link' && (
          <label>Url till utlysningen
            <span className="manual-call-url">
              <input type="url" value={url} maxLength={2000} onChange={event => setUrl(event.target.value)}
                placeholder="https://…" />
              <button type="button" className="refresh-button" disabled={busy || !url.trim()}
                onClick={() => void prefill()}>Hämta text</button>
            </span>
          </label>
        )}
        <label>Titel <span aria-hidden="true">*</span>
          <input value={title} required maxLength={500} onChange={event => setTitle(event.target.value)} />
        </label>
        <label>Beskrivning
          <textarea rows={6} value={description} onChange={event => setDescription(event.target.value)} />
        </label>
        <label>Sista ansökningsdag
          <input type="date" value={deadline} onChange={event => setDeadline(event.target.value)} />
        </label>
        <label>Behörighet
          <textarea rows={2} value={eligibility} onChange={event => setEligibility(event.target.value)} />
        </label>
        <label>Omfattning
          <textarea rows={2} value={scope} onChange={event => setScope(event.target.value)} />
        </label>
        <label>Budget och anslag
          <textarea rows={2} value={fundingNote} onChange={event => setFundingNote(event.target.value)} />
        </label>
        <label>Samverkanskrav
          <span className="manual-call-collab">
            <select value={collabFormat} onChange={event => setCollabFormat(event.target.value)}>
              <option value="">Oklart</option>
              <option value="solo">Kan sökas ensam</option>
              <option value="partner">Partner krävs</option>
            </select>
            <input value={collabDetail} maxLength={500}
              onChange={event => setCollabDetail(event.target.value)}
              placeholder="t.ex. minst 2 oberoende organisationer från 2 länder" />
          </span>
        </label>
        {!!message && <p className="manual-call-message" role="alert">{message}</p>}
        <div className="manual-call-actions">
          <button type="submit" className="refresh-button details-primary" disabled={busy}>
            {busy ? 'Sparar…' : 'Spara utlysning'}
          </button>
        </div>
      </form>
    </dialog>
  );
}