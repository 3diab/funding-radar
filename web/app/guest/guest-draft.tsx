'use client';

import { useEffect, useRef, useState } from 'react';
import { ProposalDraftEditor, type ProposalDraftEditorHandle } from '../proposal-draft-editor';
import { draftContentLimit, storeDraftHtml } from '../proposal-draft-format';
import { downloadProposal } from '../proposal-draft-download';

export interface GuestDraftTarget {
  id: number;
  title: string;
  sourceName: string;
  sourceUrl: string;
}

type LoadedDraft = Omit<GuestDraftTarget, 'id'> & { content: string; version: number };

export function GuestDraft({ call, canStart, onClose }: {
  call: GuestDraftTarget;
  canStart: boolean;
  onClose: () => void;
}) {
  const editor = useRef<ProposalDraftEditorHandle>(null);
  const [initial, setInitial] = useState<LoadedDraft | null>(null);
  const [loadRevision, setLoadRevision] = useState(0);
  const [version, setVersion] = useState(0);
  const [text, setText] = useState('');
  const [dirty, setDirty] = useState(false);
  const [saving, setSaving] = useState(false);
  const [conflict, setConflict] = useState(false);
  const [message, setMessage] = useState('');

  useEffect(() => {
    const request = new AbortController();
    fetch(`/api/guest/drafts/${call.id}`, { cache: 'no-store', signal: request.signal })
      .then(async response => {
        if (response.status === 404 && canStart) return { ...call, content: '', version: 0 };
        if (!response.ok) throw new Error();
        return await response.json() as LoadedDraft;
      })
      .then(draft => {
        if (request.signal.aborted) return;
        setInitial(draft);
        setVersion(draft.version);
      })
      .catch(() => {
        if (!request.signal.aborted) setMessage('Utkastet kunde inte hämtas.');
      });
    return () => request.abort();
  }, [call, canStart, loadRevision]);

  useEffect(() => {
    if (!dirty) return;
    function warn(event: BeforeUnloadEvent) {
      event.preventDefault();
      event.returnValue = '';
    }
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [dirty]);

  function canLeave() {
    return !saving && (!dirty || window.confirm('Du har osparade ändringar. Vill du lämna utkastet?'));
  }

  async function save() {
    if (!editor.current || saving || conflict) return;
    editor.current.flush();
    const html = editor.current.getHtml();
    const content = editor.current.getText().trim() ? storeDraftHtml(html) : '';
    if (content.length > draftContentLimit) {
      setMessage('Utkastet är för stort för att sparas. Förkorta det eller hämta en kopia.');
      return;
    }
    if (!content && version === 0) {
      setMessage('Skriv något i utkastet innan du sparar.');
      return;
    }
    setSaving(true);
    setMessage('');
    try {
      const response = await fetch(`/api/guest/drafts/${call.id}`, {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ content, version }),
      });
      if (response.status === 409) {
        setConflict(true);
        setMessage('En nyare version finns sparad. Hämta en kopia av dina ändringar innan du läser om utkastet.');
      } else if (response.status === 401 || response.status === 404) {
        setMessage('Utkastet kunde inte sparas. Hämta en kopia av dina ändringar innan du lämnar sidan.');
      } else if (response.ok) {
        const saved = await response.json() as { version: number };
        setVersion(saved.version);
        setDirty(editor.current?.getHtml() !== html);
      } else {
        const error = await response.json().catch(() => null);
        setMessage(error?.message ?? 'Utkastet kunde inte sparas. Försök igen.');
      }
    } catch {
      setMessage('Utkastet kunde inte sparas. Försök igen.');
    } finally {
      setSaving(false);
    }
  }

  function reload() {
    if (!canLeave()) return;
    setInitial(null);
    setDirty(false);
    setConflict(false);
    setMessage('');
    setLoadRevision(value => value + 1);
  }

  function download(kind: 'pdf' | 'docx') {
    const html = editor.current?.getHtml() ?? '';
    void downloadProposal(kind, details.title, details.sourceName, call.id, html)
      .catch(() => setMessage(kind === 'pdf' ? 'Kunde inte skapa PDF-filen.' : 'Kunde inte skapa .docx-filen.'));
  }

  const details = initial ?? call;
  return (
    <section className="proposal-studio">
      <button type="button" className="refresh-button" disabled={saving}
        onClick={() => { if (canLeave()) onClose(); }}>Tillbaka till utlysningarna</button>
      <h2>{details.title}</h2>
      <p><a href={details.sourceUrl}>{details.sourceName}</a></p>
      {initial ? (
        <>
          <div className="proposal-text-actions">
            <button type="button" className="proposal-action" disabled={!dirty || saving || conflict}
              onClick={() => void save()}>Spara utkast</button>
            <button type="button" className="proposal-action" disabled={!text.trim()}
              onClick={() => download('pdf')}>Hämta .pdf</button>
            <button type="button" className="proposal-action" disabled={!text.trim()}
              onClick={() => download('docx')}>Hämta .docx</button>
            {conflict && <button type="button" className="proposal-action" onClick={reload}>Läs in sparat utkast</button>}
          </div>
          <p role="status">{saving ? 'Sparar…' : dirty ? 'Osparade ändringar' : version > 0 ? 'Sparat' : 'Nytt utkast'}</p>
          <ProposalDraftEditor key={loadRevision} ref={editor} initialContent={initial.content} locked={saving}
            onPending={() => setDirty(true)} onReady={setText} onChange={(_, plainText) => setText(plainText)} />
        </>
      ) : !message && <p role="status">Hämtar utkast…</p>}
      {message && <p role="alert">{message}</p>}
    </section>
  );
}
