'use client';

import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { CompanyLibrary } from './company-library';
import { emptyProposalChat, ProposalAssistant, type ChatReply, type ChatTurn, type ProposalChat } from './proposal-assistant';
import { ProposalDraftEditor, type ProposalDraftEditorHandle } from './proposal-draft-editor';
import { draftContentLimit, storeDraftHtml } from './proposal-draft-format';
import { draftHtmlToDocx } from './proposal-draft-docx';
import { draftHtmlToPdf } from './proposal-draft-pdf';
import { ProposalText } from './proposal-text';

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
  savedContent?: string;
  problem?: 'error' | 'conflict' | 'limit';
  editorPending?: boolean;
  version: number;
  description?: string;
  notes?: string;
  turns?: ChatTurn[];
  plainText?: string;
  loadRevision?: number;
}

interface HistoryEntry {
  version: number;
  updatedAt: string;
  content: string;
}

const noTurns: ChatTurn[] = [];

function needsSave(draft: Draft) {
  return draft.content !== (draft.savedContent ?? '') && (draft.version > 0 || draft.content.trim().length > 0);
}

export function ProposalStudio({ opportunities, selectedId, onSelect, onOpenInbox, hidden }: {
  opportunities: ProposalCall[] | null;
  selectedId: number | null;
  onSelect: (id: number | null) => void;
  onOpenInbox: () => void;
  hidden: boolean;
}) {
  const [drafts, setDrafts] = useState<Record<number, Draft>>({});
  const [chats, setChats] = useState<Record<number, ProposalChat>>({});
  const [view, setView] = useState<'workspace' | 'proposals' | 'library'>('workspace');
  const [pane, setPane] = useState<'chat' | 'draft' | 'notes' | 'supplements'>('chat');
  const draftEditor = useRef<ProposalDraftEditorHandle>(null);
  const [saved, setSaved] = useState<SavedProposal[]>([]);
  const [listError, setListError] = useState(false);
  const [savingId, setSavingId] = useState<number | null>(null);
  const [removing, setRemoving] = useState<number | null>(null);
  const [removeMessage, setRemoveMessage] = useState('');
  const [exportError, setExportError] = useState('');
  const [aiUndo, setAiUndo] = useState<{ callId: number; html: string } | null>(null);
  const [listRevision, setListRevision] = useState(0);
  const [loadError, setLoadError] = useState<number | null>(null);
  const [reloadId, setReloadId] = useState<number | null>(null);
  const [history, setHistory] = useState<HistoryEntry[] | null>(null);
  const [historyOpen, setHistoryOpen] = useState(false);
  const [historyError, setHistoryError] = useState('');
  const savedCall = saved.find(item => item.opportunityId === selectedId);
  const liveCall = opportunities?.find(item => item.id === selectedId);
  const call = liveCall ?? (savedCall && { ...savedCall, id: savedCall.opportunityId, description: '' });
  const draft = selectedId === null ? undefined : drafts[selectedId];
  useEffect(() => {
    if (!hidden && selectedId !== null) {
      setView('workspace');
      setPane('chat');
    }
  }, [hidden, selectedId]);
  const hasChanges = Object.values(drafts).some(item => item.editorPending || needsSave(item));

  useEffect(() => {
    setHistory(null);
    setHistoryOpen(false);
    setHistoryError('');
  }, [selectedId]);

  function loadHistory() {
    if (selectedId === null) return;
    fetch(`/api/proposal-drafts/${selectedId}/history`, { cache: 'no-store' })
      .then(async response => {
        if (!response.ok) throw new Error();
        setHistory(await response.json());
        setHistoryError('');
      })
      .catch(() => setHistoryError('Versionerna kunde inte hämtas.'));
  }

  function restoreVersion(entry: HistoryEntry) {
    if (!draftEditor.current?.setContent(entry.content)) {
      setHistoryError('Versionen kunde inte läsas in i utkastet.');
      return;
    }
    setHistoryError('');
    loadHistory();
  }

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
        setDrafts(current => ({
          ...current,
          [selectedId]: {
            ...loaded,
            savedContent: loaded.content,
            loadRevision: (current[selectedId]?.loadRevision ?? 0) + 1,
          },
        }));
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

  useEffect(() => {
    if (!hasChanges) return;
    function warnBeforeLeaving(event: BeforeUnloadEvent) {
      event.preventDefault();
      event.returnValue = true;
    }
    window.addEventListener('beforeunload', warnBeforeLeaving);
    return () => window.removeEventListener('beforeunload', warnBeforeLeaving);
  }, [hasChanges]);

  useEffect(() => {
    if (savingId !== null || removing !== null) return;
    const queued = Object.entries(drafts).find(([key, item]) =>
      Number(key) !== reloadId && !item.problem && item.content.length <= draftContentLimit && needsSave(item));
    if (!queued) return;
    const [key, snapshot] = queued;
    const id = Number(key);
    const metadata = opportunities?.find(item => item.id === id) ?? saved.find(item => item.opportunityId === id);

    async function save() {
      setSavingId(id);
      function stop(problem: Draft['problem']) {
        setDrafts(current => ({ ...current, [id]: { ...current[id], problem } }));
      }

      try {
        const response = await fetch(`/api/proposal-drafts/${id}`, {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ content: snapshot.content, version: snapshot.version }),
        });
        if (response.status === 409) {
          stop('conflict');
          return;
        }
        if (response.status === 413) {
          stop('limit');
          return;
        }
        if (!response.ok) throw new Error();
        const { version, updatedAt, notes }: { version: number; updatedAt: string; notes?: string } = await response.json();
        setDrafts(current => ({
          ...current, [id]: {
            ...current[id], version, savedContent: snapshot.content, notes: current[id].notes ?? notes,
          },
        }));
        if (metadata) {
          setSaved(current => [{ opportunityId: id, title: metadata.title, sourceName: metadata.sourceName,
            version, updatedAt }, ...current.filter(item => item.opportunityId !== id)]);
        } else {
          setListRevision(current => current + 1);
        }
      } catch {
        stop('error');
      } finally {
        setSavingId(null);
      }
    }

    // The editor has already coalesced this snapshot. Only one versioned write runs at a time.
    void save();
  }, [drafts, opportunities, reloadId, removing, saved, savingId]);

  async function remove(item: SavedProposal) {
    if (!window.confirm(`Ta bort förslaget för ”${item.title}”? Utkast, samtal och arbetsanteckningar tas bort för alla i Funding Radar.`)) return;
    setRemoving(item.opportunityId);
    setRemoveMessage('');
    try {
      const response = await fetch(`/api/proposal-drafts/${item.opportunityId}?version=${item.version}`, { method: 'DELETE' });
      if (response.status === 403) {
        setRemoveMessage('Förslaget kan endast tas bort av en administratör.');
        return;
      }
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
      setChats(current => {
        const remaining = { ...current };
        delete remaining[item.opportunityId];
        return remaining;
      });
      if (item.opportunityId === selectedId) onSelect(null);
      setRemoveMessage('Förslaget är borttaget.');
    } catch {
      setRemoveMessage('Förslaget kunde inte tas bort. Försök igen.');
    } finally {
      setRemoving(null);
    }
  }

  function recordReply(call: ProposalCall, reply: ChatReply) {
    const rewrite = reply.turn.draftText;
    if (rewrite) {
      // Only replace the draft when the full text went to the model, generation
      // finished, the call and the editor are unchanged; otherwise show, don't apply.
      const guard = reply.guard;
      let applied = false;
      if (guard && guard.callId === call.id && !guard.excerpted && !reply.turn.truncated
        && draftEditor.current && guard.draftAtSend === draftEditor.current.getText()) {
        const previousHtml = draftEditor.current.getHtml();
        applied = draftEditor.current.setContent(rewrite);
        if (applied) setAiUndo({ callId: call.id, html: previousHtml });
      }
      reply.turn = { ...reply.turn, rewriteApplied: applied };
    }
    setDrafts(current => {
      const existing = current[call.id];
      if (!existing) return current;
      return {
        ...current,
        [call.id]: {
          ...existing,
          version: reply.createdVersion ?? existing.version,
          notes: reply.notes,
          turns: [...(existing.turns ?? noTurns), reply.turn],
        },
      };
    });
    setListRevision(current => current + 1);
  }

  function download(kind: 'pdf' | 'docx' = 'pdf') {
    if (!call) return;
    const html = draftEditor.current?.getHtml() ?? '';
    if (kind === 'pdf') {
      void draftHtmlToPdf(call.title, call.sourceName, html)
        .then(file => saveBlob(file, `ovningsutkast-${call.id}.pdf`))
        .catch(() => setExportError('Kunde inte skapa PDF-filen.'));
      return;
    }
    void draftHtmlToDocx(call.title, call.sourceName, html)
      .then(file => saveBlob(file, `ovningsutkast-${call.id}.docx`))
      .catch(() => setExportError('Kunde inte skapa .docx-filen.'));
  }

  function saveBlob(file: Blob, name: string) {
    const url = URL.createObjectURL(file);
    const link = document.createElement('a');
    link.href = url;
    link.download = name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }

  const showWorkspace = view === 'workspace' && call !== undefined;
  const draftLocked = call !== undefined && (removing === call.id || reloadId === call.id);
  const draftStatus = draft?.content.length > draftContentLimit || draft?.problem === 'limit'
    ? 'Utkastet är för stort för att sparas. Förkorta det eller hämta en kopia.'
    : draft?.problem === 'conflict'
    ? 'En nyare version finns sparad. Hämta ditt utkast innan du läser in den sparade versionen.'
    : draft?.problem === 'error' ? 'Autosparningen misslyckades.'
    : savingId === call?.id || (draft && (draft.editorPending || needsSave(draft))) ? 'Sparar…'
    : draft?.content ? 'Sparat' : '';

  return (
    <main className="shell inbox proposal-studio" hidden={hidden}>
      <div className="proposal-studio-bar">
        <h2>Förslagsverkstad</h2>
        <nav aria-label="Förslagsverkstad">
          {call && <button type="button" className="proposal-action" aria-current={showWorkspace ? 'page' : undefined}
            onClick={() => setView('workspace')}>Arbetsyta</button>}
          <button type="button" className="proposal-action" aria-current={!showWorkspace && view !== 'library' ? 'page' : undefined}
            onClick={() => setView('proposals')}>Alla förslag</button>
          <button type="button" className="proposal-action" aria-current={view === 'library' ? 'page' : undefined}
            onClick={() => setView('library')}>Företagsunderlag</button>
        </nav>
      </div>
      {view === 'library' && <CompanyLibrary />}
      {call && <section className="proposal-workbench" hidden={!showWorkspace}>
        <header className="proposal-workbench-header">
          <div className="proposal-call">
            <h3>{call.title}</h3>
            {(call.description || draft?.description)
              ? <details>
                <summary>{call.sourceName} · Om utlysningen</summary>
                <p className="details-description">{call.description || draft?.description}</p>
              </details>
              : <p>{call.sourceName}</p>}
          </div>
          <nav className="proposal-workbench-nav" aria-label="Arbetsytans vyer">
            <button type="button" className="proposal-action" aria-pressed={pane === 'chat'}
              onClick={() => setPane('chat')}>Samtal</button>
            <button type="button" className="proposal-action" aria-pressed={pane === 'draft'}
              onClick={() => setPane('draft')}>Utkast</button>
            <button type="button" className="proposal-action" aria-pressed={pane === 'notes'}
              onClick={() => setPane('notes')}>Arbetsanteckningar</button>
            <button type="button" className="proposal-action" aria-pressed={pane === 'supplements'}
              onClick={() => setPane('supplements')}>Underlag</button>
          </nav>
        </header>
        {loadError === call.id && <p className="proposal-load" role="alert">
          Förslaget kunde inte hämtas.{' '}
          <button type="button" className="proposal-action" onClick={() => setReloadId(call.id)}>Försök igen</button>
        </p>}
        {!draft && loadError !== call.id && <p className="proposal-load" role="status">Öppnar arbetsytan…</p>}
        {draft && <>
          <ProposalAssistant key={call.id} active={showWorkspace && pane === 'chat' && !hidden}
            callId={call.id} draft={draft.plainText ?? ''} draftLocked={draftLocked}
            readDraft={() => draftEditor.current?.getText() ?? draft.plainText ?? ''}
            turns={draft.turns ?? noTurns} chat={chats[call.id] ?? emptyProposalChat}
            onChange={update => setChats(current => ({
              ...current, [call.id]: update(current[call.id] ?? emptyProposalChat),
            }))}
            onReply={reply => recordReply(call, reply)}
            undoDraft={aiUndo?.callId === call.id ? () => {
              const previous = aiUndo;
              setAiUndo(null);
              if (previous) draftEditor.current?.setContent(storeDraftHtml(previous.html));
            } : undefined}
            onInsert={suggestion => draftEditor.current?.append(suggestion) ?? false} />
          <section className="proposal-document" hidden={pane !== 'draft'} aria-labelledby="proposal-draft-title">
            <div className="proposal-document-bar">
              <h3 id="proposal-draft-title">Övningsutkast</h3>
              {!!draft.plainText?.trim() && <button type="button" className="proposal-action" onClick={() => download('pdf')}>Hämta .pdf</button>}
              {!!draft.plainText?.trim() && <button type="button" className="proposal-action" onClick={() => download('docx')}>Hämta .docx</button>}
              <button type="button" className="proposal-action" aria-expanded={historyOpen} onClick={() => {
                setHistoryOpen(open => !open);
                if (history === null) loadHistory();
              }}>Versioner</button>
              {!!exportError && <p role="alert">{exportError}</p>}
            </div>
            {historyOpen && <>
              {!!historyError && <p role="alert">{historyError}</p>}
              {history === null && !historyError && <p className="proposal-load" role="status">Hämtar versioner…</p>}
              {history?.length ? <ul className="proposal-history">
                {[...history].reverse().map(entry => (
                  <li key={entry.version}>
                    <span>Version {entry.version} · {new Date(entry.updatedAt).toLocaleString('sv-SE',
                      { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Europe/Stockholm' })} · {entry.content.length} tecken</span>
                    <button type="button" className="proposal-action" onClick={() => restoreVersion(entry)}>Läs in</button>
                  </li>
                ))}
              </ul> : history !== null && <p>Inga äldre versioner ännu.</p>}
            </>}
            {draftStatus && <p className="proposal-draft-status" role="status">{draftStatus}</p>}
            {draft.problem === 'error' && <button type="button" className="proposal-action"
              onClick={() => setDrafts(current => ({
                ...current, [call.id]: { ...current[call.id], problem: undefined },
              }))}>Försök igen</button>}
            {draft.problem === 'conflict' && <button type="button" className="proposal-action" disabled={draftLocked}
              onClick={() => setReloadId(call.id)}>Läs in sparad version</button>}
            <ProposalDraftEditor key={`${call.id}:${draft.loadRevision}`} ref={draftEditor}
              initialContent={draft.content} locked={draftLocked}
              onReady={plainText => setDrafts(current => {
                const existing = current[call.id];
                if (!existing || existing.loadRevision !== draft.loadRevision || existing.plainText === plainText) return current;
                return { ...current, [call.id]: { ...existing, plainText } };
              })}
              onPending={() => setDrafts(current => {
                const existing = current[call.id];
                if (!existing || existing.loadRevision !== draft.loadRevision || existing.editorPending) return current;
                return { ...current, [call.id]: { ...existing, editorPending: true } };
              })}
              onChange={(content, plainText) => setDrafts(current => {
                const existing = current[call.id];
                if (!existing || existing.loadRevision !== draft.loadRevision) return current;
                const problem = existing.problem === 'limit' && existing.content !== content ? undefined : existing.problem;
                return { ...current, [call.id]: { ...existing, content, plainText, problem, editorPending: false } };
              })} />
          </section>
          <section className="proposal-document" hidden={pane !== 'notes'} aria-label="Arbetsanteckningar">
            {draft.notes ? <>
              <div className="proposal-document-bar">
                <a className="proposal-action" href={`/api/proposal-drafts/${call.id}/notes`}>Hämta arbetsanteckningar .txt</a>
              </div>
              <ProposalText text={draft.notes} />
            </> : <p>Anteckningarna visas här när assistenten har arbetat med förslaget.</p>}
          </section>
          <Supplements key={call.id} callId={call.id} hidden={pane !== 'supplements'} />
        </>}
      </section>}
      {!showWorkspace && view !== 'library' && <section className="proposal-list">
        <div className="proposal-document-bar">
          <h3>Alla förslag</h3>
          <button type="button" className="proposal-action" onClick={onOpenInbox}>Välj utlysning i inkorgen</button>
        </div>
        {listError && <p role="alert">Sparade förslag kunde inte hämtas.</p>}
        {!listError && saved.length === 0 && <p>Inga förslag sparade ännu.</p>}
        {saved.length > 0 && <ul className="source-list">
          {saved.map(item => (
            <li key={item.opportunityId}>
              <div><strong>{item.title}</strong><span>{item.sourceName} · {new Date(item.updatedAt)
                .toLocaleString('sv-SE', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Europe/Stockholm' })}</span></div>
              <div className="proposal-list-actions">
                <button type="button" className="proposal-action" onClick={() => {
                  onSelect(item.opportunityId);
                  setView('workspace');
                  setPane('chat');
                }}>Öppna</button>
                <button type="button" className="proposal-action" aria-label={`Ta bort förslaget för ${item.title}`}
                  disabled={savingId !== null || removing !== null} onClick={() => void remove(item)}>
                  {removing === item.opportunityId ? 'Tar bort…' : 'Ta bort'}
                </button>
              </div>
            </li>
          ))}
        </ul>}
        {removeMessage && <p role="status">{removeMessage}</p>}
      </section>}
    </main>
  );
}

type Supplement = { id: number; text: string; sourceUrl: string | null; addedBy: string; addedAt: string };

// User-supplied material for the call. Separate rows on the server, so neither
// a discovery refresh nor a source edit can overwrite what the team added here.
function Supplements({ callId, hidden }: { callId: number; hidden: boolean }) {
  const [items, setItems] = useState<Supplement[] | null>(null);
  const [text, setText] = useState('');
  const [sourceUrl, setSourceUrl] = useState('');
  const [file, setFile] = useState<File | null>(null);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    const controller = new AbortController();
    fetch(`/api/opportunities/${callId}/supplements`, { cache: 'no-store', signal: controller.signal })
      .then(async response => {
        if (response.ok) setItems(await response.json() as Supplement[]);
        else setError('Underlagen kunde inte hämtas.');
      })
      .catch(() => { /* aborted or offline: keep the empty list */ });
    return () => controller.abort();
  }, [callId]);

  async function reload() {
    const response = await fetch(`/api/opportunities/${callId}/supplements`, { cache: 'no-store' });
    if (response.ok) setItems(await response.json() as Supplement[]);
  }

  async function add(event: FormEvent) {
    event.preventDefault();
    setPending(true);
    setError('');
    try {
      const body = new FormData();
      body.set('text', text);
      body.set('sourceUrl', sourceUrl);
      if (file) body.set('file', file);
      const response = await fetch(`/api/opportunities/${callId}/supplements`, { method: 'POST', body });
      if (!response.ok) {
        setError((await response.json() as { message?: string }).message ?? 'Underlaget kunde inte sparas.');
        return;
      }
      setText('');
      setSourceUrl('');
      setFile(null);
      await reload();
    } finally {
      setPending(false);
    }
  }

  async function remove(item: Supplement) {
    const response = await fetch(`/api/opportunities/${callId}/supplements/${item.id}`, { method: 'DELETE' });
    if (response.ok) setItems(current => current?.filter(row => row.id !== item.id) ?? null);
  }

  return (
    <section className="proposal-document" hidden={hidden} aria-label="Underlag från dig">
      <div className="proposal-document-bar">
        <h3>Underlag från dig</h3>
      </div>
      {error && <p role="alert">{error}</p>}
      {items === null ? <p className="proposal-load" role="status">Hämtar underlag…</p> : <>
        {items.length > 0 && <ul className="proposal-supplements">
          {items.map(item => (
            <li key={item.id}>
              <div>
                <span>{item.addedBy} · {new Date(item.addedAt).toLocaleString('sv-SE', {
                  dateStyle: 'medium', timeStyle: 'short', timeZone: 'Europe/Stockholm',
                })}</span>
                {item.sourceUrl && <a href={item.sourceUrl} target="_blank" rel="noopener noreferrer">Källa ↗</a>}
                <p>{item.text.length > 300 ? `${item.text.slice(0, 300)}…` : item.text}</p>
              </div>
              <button type="button" className="proposal-action" onClick={() => void remove(item)}>Ta bort</button>
            </li>
          ))}
        </ul>}
        {items.length === 0 && <p>Inget underlag ännu. Det du lägger till här når assistenten och påverkas
          inte av kommande söksvep.</p>}
      </>}
      <form className="supplement-form" onSubmit={add}>
        <textarea rows={3} value={text} onChange={event => setText(event.target.value)}
          placeholder="Klistra in text från utlysningen, handledningen eller mejlen…" />
        <div className="supplement-form-row">
          <input type="url" value={sourceUrl} onChange={event => setSourceUrl(event.target.value)}
            placeholder="Källans URL (valfritt)" />
          <input type="file" accept=".pdf,.docx,.txt" onChange={event => setFile(event.target.files?.[0] ?? null)} />
          <button type="submit" className="proposal-action" disabled={pending || (!text.trim() && !file)}>
            {pending ? 'Sparar…' : 'Lägg till'}
          </button>
        </div>
      </form>
    </section>
  );
}
