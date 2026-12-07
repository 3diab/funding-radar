'use client';

import { useEffect, useState } from 'react';

interface ProposalCall {
  id: number;
  title: string;
  sourceName: string;
  description: string;
}

interface SavedProposal {
  opportunityId: number;
  title: string;
  sourceName: string;
  updatedAt: string;
  version: number;
}

interface Draft {
  content: string;
  version: number;
  description?: string;
}

export function ProposalStudio({ opportunities, selectedId, onSelect, hidden }: {
  opportunities: ProposalCall[] | null;
  selectedId: number | null;
  onSelect: (id: number | null) => void;
  hidden: boolean;
}) {
  const [drafts, setDrafts] = useState<Record<number, Draft>>({});
  const [saved, setSaved] = useState<SavedProposal[]>([]);
  const [listError, setListError] = useState(false);
  const [saving, setSaving] = useState(false);
  const [removing, setRemoving] = useState<number | null>(null);
  const [removeMessage, setRemoveMessage] = useState('');
  const [listRevision, setListRevision] = useState(0);
  const [feedback, setFeedback] = useState<{ id: number; text: string; conflict?: boolean } | null>(null);
  const [loadError, setLoadError] = useState<number | null>(null);
  const [reloadId, setReloadId] = useState<number | null>(null);
  const savedCall = saved.find(item => item.opportunityId === selectedId);
  const liveCall = opportunities?.find(item => item.id === selectedId);
  const call = liveCall ?? (savedCall && { ...savedCall, id: savedCall.opportunityId, description: '' });
  const draft = selectedId === null ? undefined : drafts[selectedId];
  const currentFeedback = feedback?.id === selectedId ? feedback : null;

  useEffect(() => {
    if (hidden) return;
    const request = new AbortController();
    setListError(false);
    fetch('/api/proposal-drafts', { cache: 'no-store', signal: request.signal })
      .then(async response => {
        if (!response.ok) throw new Error();
        const rows: SavedProposal[] = await response.json();
        if (!request.signal.aborted) setSaved(rows);
      })
      .catch(() => { if (!request.signal.aborted) setListError(true); });
    return () => request.abort();
  }, [hidden, listRevision]);

  const needsDraft = !draft || (reloadId !== null && reloadId === selectedId);
  useEffect(() => {
    if (hidden || selectedId === null || !needsDraft) return;
    const request = new AbortController();
    setLoadError(null);
    fetch(`/api/proposal-drafts/${selectedId}`, { cache: 'no-store', signal: request.signal })
      .then(async response => {
        if (!response.ok && response.status !== 404) throw new Error();
        const loaded: Draft = response.ok ? await response.json() : { content: '', version: 0 };
        if (request.signal.aborted) return;
        setDrafts(current => ({ ...current, [selectedId]: loaded }));
        setFeedback(current => current?.id === selectedId ? null : current);
        setReloadId(null);
      })
      .catch(() => {
        if (!request.signal.aborted) {
          setLoadError(selectedId);
          setReloadId(null);
        }
      });
    return () => request.abort();
  }, [hidden, needsDraft, reloadId, selectedId]);

  async function save() {
    if (!call || !draft) return;
    setSaving(true);
    setFeedback(null);
    try {
      const response = await fetch(`/api/proposal-drafts/${call.id}`, {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ content: draft.content, version: draft.version }),
      });
      if (response.status === 409) {
        setFeedback({ id: call.id, conflict: true, text: 'Någon har sparat en nyare version. Hämta ditt utkast innan du läser in den sparade versionen.' });
        return;
      }
      if (!response.ok) throw new Error();
      const result: { version: number; updatedAt: string } = await response.json();
      setDrafts(current => ({ ...current, [call.id]: { ...draft, version: result.version } }));
      setSaved(current => [{ opportunityId: call.id, title: call.title, sourceName: call.sourceName,
        updatedAt: result.updatedAt, version: result.version }, ...current.filter(item => item.opportunityId !== call.id)]);
      setFeedback({ id: call.id, text: 'Utkastet är sparat.' });
    } catch {
      setFeedback({ id: call.id, text: 'Utkastet kunde inte sparas. Försök igen.' });
    } finally {
      setSaving(false);
    }
  }

  async function remove(item: SavedProposal) {
    if (!window.confirm(`Ta bort det sparade utkastet för ”${item.title}”? Utkastet tas bort för alla i Funding Radar.`)) return;
    setRemoving(item.opportunityId);
    setRemoveMessage('');
    try {
      const response = await fetch(`/api/proposal-drafts/${item.opportunityId}?version=${item.version}`, { method: 'DELETE' });
      if (response.status === 409) {
        setRemoveMessage('En nyare version finns sparad. Öppna den innan du försöker igen.');
        setListRevision(current => current + 1);
        return;
      }
      if (!response.ok) throw new Error();
      setSaved(current => current.filter(row => row.opportunityId !== item.opportunityId));
      setDrafts(current => {
        const remaining = { ...current };
        delete remaining[item.opportunityId];
        return remaining;
      });
      setFeedback(current => current?.id === item.opportunityId ? null : current);
      setRemoveMessage('Utkastet är borttaget.');
    } catch {
      setRemoveMessage('Utkastet kunde inte tas bort. Försök igen.');
    } finally {
      setRemoving(null);
    }
  }

  function download() {
    if (!call) return;
    const file = new Blob([`ÖVNINGSUTKAST – EJ FÖR INSÄNDNING\n${call.title}\n${call.sourceName}\n\n${draft?.content ?? ''}`],
      { type: 'text/plain;charset=utf-8' });
    const url = URL.createObjectURL(file);
    const link = document.createElement('a');
    link.href = url;
    link.download = `ovningsutkast-${call.id}.txt`;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }

  return (
    <main className="shell inbox" hidden={hidden}>
      <div className="section-heading"><h2>Förslagsverkstad</h2></div>
      <section className="notice proposal-draft">
        <h3>Sparade utkast</h3>
        {listError && <p role="alert">Sparade utkast kunde inte hämtas.</p>}
        {!listError && saved.length === 0 && <p>Inga utkast sparade ännu.</p>}
        {saved.length > 0 && <ul className="source-list">
          {saved.map(item => (
            <li key={item.opportunityId}>
              <div><strong>{item.title}</strong><span>{item.sourceName} · {new Date(item.updatedAt)
                .toLocaleString('sv-SE', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Europe/Stockholm' })}</span></div>
              <div>
                <button type="button" className="refresh-button" onClick={() => onSelect(item.opportunityId)}>Fortsätt</button>{' '}
                <button type="button" className="refresh-button" aria-label={`Ta bort utkast för ${item.title}`}
                  disabled={saving || removing !== null} onClick={() => void remove(item)}>
                  {removing === item.opportunityId ? 'Tar bort…' : 'Ta bort'}
                </button>
              </div>
            </li>
          ))}
        </ul>}
        {removeMessage && <p role="status">{removeMessage}</p>}
      </section>
      <section className="notice proposal-draft">
        <label htmlFor="proposal-call"><strong>Utlysning från inkorgen</strong></label>
        <select id="proposal-call" className="refresh-button" value={liveCall?.id ?? ''}
          disabled={!opportunities?.length}
          onChange={event => onSelect(event.target.value ? Number(event.target.value) : null)}>
          <option value="">Välj en utlysning</option>
          {opportunities?.map(item => (
            <option key={item.id} value={item.id}>{item.title} · {item.sourceName}</option>
          ))}
        </select>
        {!opportunities?.length && <p>Inga utlysningar är tillgängliga från inkorgen just nu.</p>}
      </section>
      {call && (
        <section className="notice proposal-draft">
          <h3>{call.title}</h3>
          {(call.description || draft?.description) && <p className="details-description">{call.description || draft?.description}</p>}
          <h4><label htmlFor="proposal-draft">Övningsutkast</label></h4>
          {loadError === call.id && <p role="alert">Den sparade versionen kunde inte hämtas.</p>}
          {!draft && loadError !== call.id && <p role="status">Hämtar utkast…</p>}
          {draft && <>
            <textarea id="proposal-draft" value={draft.content} rows={8} maxLength={100000}
              disabled={saving || removing === call.id || reloadId === call.id} onChange={event => {
                const content = event.target.value;
                setDrafts(current => ({ ...current, [call.id]: { ...draft, content } }));
                if (!currentFeedback?.conflict) setFeedback(null);
              }} />
            <p>Spara utkastet för att fortsätta senare.</p>
            <button type="button" className="refresh-button"
              disabled={saving || removing !== null || reloadId === call.id || currentFeedback?.conflict || (draft.version === 0 && !draft.content.trim())}
              onClick={save}>{saving ? 'Sparar…' : 'Spara utkast'}</button>{' '}
            <button type="button" className="refresh-button" disabled={!draft.content.trim()} onClick={download}>
              Hämta övningsutkast
            </button>{' '}
            {currentFeedback?.conflict && (
              <button type="button" className="refresh-button" disabled={reloadId === call.id}
                onClick={() => setReloadId(call.id)}>Läs in sparad version</button>
            )}
            {currentFeedback && <p role="status">{currentFeedback.text}</p>}
          </>}
        </section>
      )}
    </main>
  );
}
