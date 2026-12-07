'use client';

import { useEffect, useState } from 'react';

interface Rehearsal {
  call: string;
  callUrl: string;
  ficheUrl: string;
  project: string;
  checks: { label: string; value: string; section: string }[];
  draft: string;
}

export function ProposalStudio() {
  const [rehearsal, setRehearsal] = useState<Rehearsal | null>(null);
  const [draft, setDraft] = useState('');
  const [error, setError] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    const signal = controller.signal;

    async function load() {
      try {
        const response = await fetch('/api/proposal-studio', { cache: 'no-store', signal });
        if (!response.ok) throw new Error();
        const study: Rehearsal = await response.json();
        if (signal.aborted) return;
        setRehearsal(study);
        setDraft(study.draft);
      } catch {
        if (!signal.aborted) setError(true);
      }
    }

    void load();
    return () => controller.abort();
  }, []);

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
      {error && <p role="alert">Förslagsverkstaden kunde inte öppnas.</p>}
      {!error && !rehearsal && <p role="status">Hämtar övningen…</p>}
      {rehearsal && (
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
