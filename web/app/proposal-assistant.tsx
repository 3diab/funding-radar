'use client';

import { FormEvent, useEffect, useRef, useState } from 'react';

export function ProposalAssistant({ callId, draft, onInsert }: {
  callId: number;
  draft: string;
  onInsert: (suggestion: string) => void;
}) {
  const [instruction, setInstruction] = useState('');
  const [callMaterial, setCallMaterial] = useState('');
  const [suggestion, setSuggestion] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const request = useRef<AbortController | null>(null);
  useEffect(() => () => request.current?.abort(), []);

  async function generate(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (request.current || !instruction.trim() || draft.length > 30000) return;
    const controller = new AbortController();
    request.current = controller;
    setBusy(true);
    setError('');
    try {
      const response = await fetch(`/api/proposal-drafts/${callId}/assistant`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ instruction, draft, callMaterial }),
        signal: controller.signal,
      });
      const result = await response.json();
      if (!response.ok || typeof result.suggestion !== 'string') {
        throw new Error(result.message || 'AI-assistenten kunde inte svara.');
      }
      setSuggestion(result.suggestion);
    } catch (problem) {
      if (!controller.signal.aborted) {
        setError(problem instanceof Error && !(problem instanceof SyntaxError)
          ? problem.message : 'AI-assistenten kunde inte svara.');
      }
    } finally {
      request.current = null;
      if (!controller.signal.aborted) setBusy(false);
    }
  }

  return (
    <section className="notice proposal-draft">
      <h3>AI-assistent</h3>
      <form className="company-library-form" onSubmit={generate}>
        <label>
          Vad vill du ha hjälp med?
          <textarea required maxLength={4000} rows={3} value={instruction}
            onChange={event => setInstruction(event.target.value)} />
        </label>
        <label>
          Text från utlysningens dokument (valfritt)
          <textarea maxLength={20000} rows={4} value={callMaterial}
            onChange={event => setCallMaterial(event.target.value)} />
        </label>
        {draft.length > 30000 && <p>AI-assistenten kan läsa utkast på högst 30 000 tecken.</p>}
        <div><button type="submit" className="refresh-button"
          disabled={busy || !instruction.trim() || draft.length > 30000}>Be om förslag</button></div>
      </form>
      {busy && <p role="status">AI-assistenten arbetar…</p>}
      {error && <p role="alert">{error}</p>}
      {suggestion && <>
        <h4>Förslag från AI-assistenten</h4>
        <p className="details-description">{suggestion}</p>
        <button type="button" className="refresh-button" disabled={busy || draft.length + suggestion.length + 2 > 100000}
          onClick={() => { onInsert(suggestion); setSuggestion(''); }}>Lägg till i utkastet</button>
      </>}
    </section>
  );
}
