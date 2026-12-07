'use client';

import { FormEvent, useEffect, useState } from 'react';

const categories = {
  profile: 'Företagsprofil',
  project: 'Projektreferenser',
  proposal: 'Tidigare ansökningar',
} as const;
type Kind = keyof typeof categories;

interface Summary {
  id: number;
  kind: Kind;
  title: string;
  approved: boolean;
}

interface Entry extends Summary {
  content: string;
  sourceUrl: string | null;
  version: number;
}
interface Attachment {
  id: number;
  name: string;
  size: number;
}

const categoryKeys = Object.keys(categories) as Kind[];
const emptyEntry = (kind: Kind): Entry => ({
  id: 0, kind, title: '', content: '', sourceUrl: '', approved: false, version: 0,
});
const reviewProfile: Entry = {
  ...emptyEntry('profile'),
  title: '3D Interactive STHLM AB',
  content: '3D Interactive STHLM AB utvecklar interaktiva 3D-lösningar inom AR, VR och XR. Företagets publika erbjudande omfattar bland annat produktvisualisering, 3D-skanning, digitala tvillingar och immersiva lösningar för utbildning och tillverkning.',
  sourceUrl: 'https://www.3dinteractive.se/',
};

export function CompanyLibrary() {
  const [kind, setKind] = useState<Kind>('profile');
  const [rows, setRows] = useState<Summary[] | null>(null);
  const [editor, setEditor] = useState<Entry | null>(null);
  const [attachments, setAttachments] = useState<Attachment[]>([]);
  const [files, setFiles] = useState<File[]>([]);
  const [pending, setPending] = useState(false);
  const [message, setMessage] = useState('');
  const [listError, setListError] = useState(false);

  useEffect(() => {
    const request = new AbortController();
    fetch('/api/company-library', { cache: 'no-store', signal: request.signal })
      .then(async response => {
        if (!response.ok) throw new Error();
        const items: Summary[] = await response.json();
        if (!request.signal.aborted) setRows(items);
      })
      .catch(() => { if (!request.signal.aborted) setListError(true); });
    return () => request.abort();
  }, []);

  async function edit(id: number) {
    setPending(true);
    setMessage('');
    try {
      const [response, fileResponse] = await Promise.all([
        fetch(`/api/company-library/${id}`, { cache: 'no-store' }),
        fetch(`/api/company-library/${id}/files`, { cache: 'no-store' }),
      ]);
      if (!response.ok || !fileResponse.ok) throw new Error();
      const [entry, attached] = await Promise.all([response.json(), fileResponse.json()]);
      setFiles([]);
      setAttachments(attached);
      setEditor(entry);
    } catch {
      setMessage('Underlaget kunde inte öppnas.');
    } finally {
      setPending(false);
    }
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!editor) return;
    setPending(true);
    setMessage('');
    try {
      const response = await fetch(editor.id ? `/api/company-library/${editor.id}` : '/api/company-library', {
        method: editor.id ? 'PUT' : 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(editor),
      });
      if (!response.ok) {
        const result = await response.json().catch(() => null);
        throw new Error(result?.message ?? 'Underlaget kunde inte sparas.');
      }
      let entry: Entry = await response.json();
      setRows(current => [entry, ...(current ?? []).filter(row => row.id !== entry.id)]);
      setKind(entry.kind);
      setEditor(entry);
      for (const file of files) {
        const form = new FormData();
        form.append('file', file);
        const upload = await fetch(`/api/company-library/${entry.id}/files?version=${entry.version}`, {
          method: 'POST', body: form,
        });
        if (!upload.ok) {
          const result = await upload.json().catch(() => null);
          throw new Error(`Underlaget är sparat. ${file.name} kunde inte laddas upp. ${result?.message ?? 'Försök igen.'}`);
        }
        const attached: Attachment & { version: number } = await upload.json();
        entry = { ...entry, version: attached.version };
        setEditor(entry);
        setAttachments(current => [...current, attached]);
        setFiles(current => current.filter(item => item !== file));
      }
      setEditor(null);
      setMessage('Underlaget är sparat.');
    } catch (error) {
      setMessage(error instanceof Error ? error.message : 'Underlaget kunde inte sparas.');
    } finally {
      setPending(false);
    }
  }

  async function remove() {
    if (!editor?.id || !window.confirm(`Ta bort ”${editor.title}” och dess bifogade filer från företagsunderlaget?`)) return;
    setPending(true);
    setMessage('');
    try {
      const response = await fetch(`/api/company-library/${editor.id}?version=${editor.version}`, { method: 'DELETE' });
      if (!response.ok) {
        const result = await response.json().catch(() => null);
        throw new Error(result?.message ?? 'Underlaget kunde inte tas bort.');
      }
      setRows(current => current?.filter(row => row.id !== editor.id) ?? []);
      setEditor(null);
      setMessage('Underlaget är borttaget.');
    } catch (error) {
      setMessage(error instanceof Error ? error.message : 'Underlaget kunde inte tas bort.');
    } finally {
      setPending(false);
    }
  }

  async function removeFile(file: Attachment) {
    if (!editor || !window.confirm(`Ta bort filen ”${file.name}”?`)) return;
    setPending(true);
    setMessage('');
    try {
      const response = await fetch(`/api/company-library/${editor.id}/files/${file.id}?version=${editor.version}`, {
        method: 'DELETE',
      });
      if (!response.ok) {
        const result = await response.json().catch(() => null);
        throw new Error(result?.message ?? 'Filen kunde inte tas bort.');
      }
      const { version } = await response.json();
      setEditor({ ...editor, version });
      setAttachments(current => current.filter(item => item.id !== file.id));
      setMessage('Filen är borttagen.');
    } catch (error) {
      setMessage(error instanceof Error ? error.message : 'Filen kunde inte tas bort.');
    } finally {
      setPending(false);
    }
  }

  const shown = rows?.filter(row => row.kind === kind) ?? [];
  return (
    <section className="notice proposal-draft" aria-labelledby="company-library-heading">
      <div className="section-heading">
        <h3 id="company-library-heading">Företagsunderlag</h3>
        <button type="button" className="refresh-button" disabled={pending || editor !== null || rows === null}
          onClick={() => {
            setMessage('');
            setFiles([]);
            setAttachments([]);
            setEditor(kind === 'profile' && shown.length === 0 ? reviewProfile : emptyEntry(kind));
          }}>Lägg till underlag</button>
      </div>
      <label htmlFor="company-category">Kategori</label>
      <select id="company-category" className="refresh-button" value={kind} disabled={pending || editor !== null}
        onChange={event => setKind(event.target.value as Kind)}>
        {categoryKeys.map(key => <option key={key} value={key}>{categories[key]}</option>)}
      </select>
      {listError && <p role="alert">Företagsunderlaget kunde inte hämtas.</p>}
      {!listError && rows === null && <p role="status">Hämtar företagsunderlag…</p>}
      {!listError && rows !== null && shown.length === 0 && <p>Inga underlag i den här kategorin ännu.</p>}
      {shown.length > 0 && (
        <ul className="source-list">
          {shown.map(row => (
            <li key={row.id}>
              <div><strong>{row.title}</strong><span>{row.approved ? 'Godkänt' : 'För granskning'}</span></div>
              <button type="button" className="refresh-button" disabled={pending || editor !== null}
                onClick={() => void edit(row.id)}>Öppna</button>
            </li>
          ))}
        </ul>
      )}
      {editor && (
        <form className="company-library-form" onSubmit={save}>
          <label>Titel<input value={editor.title} maxLength={200} required disabled={pending}
            onChange={event => setEditor({ ...editor, title: event.target.value })} /></label>
          <label>Källänk (valfritt)<input type="url" value={editor.sourceUrl ?? ''} maxLength={2048} disabled={pending}
            onChange={event => setEditor({ ...editor, sourceUrl: event.target.value })} /></label>
          <label>{editor.kind === 'proposal' ? 'Ansökningstext (valfritt)' : 'Textunderlag (valfritt)'}
            <textarea rows={7} value={editor.content} maxLength={120000} disabled={pending}
              onChange={event => setEditor({ ...editor, content: event.target.value })} />
          </label>
          <label>Bilagor<input type="file" multiple accept=".pdf,.doc,.docx,.xls,.xlsx,.ppt,.pptx"
            disabled={pending} aria-describedby="company-files-help" onChange={event => {
              const picked = Array.from(event.target.files ?? []);
              event.target.value = '';
              if (picked.some(file => file.size === 0 || file.size > 25 * 1024 * 1024)) {
                setMessage('Filer måste vara större än 0 byte och högst 25 MB.');
                return;
              }
              setFiles(current => [...current, ...picked]);
              setMessage('');
            }} /></label>
          <p id="company-files-help">PDF och Office-filer upp till 25 MB per fil. Bilagorna laddas upp när du sparar.</p>
          {(attachments.length > 0 || files.length > 0) && <ul className="source-list">
            {attachments.map(file => <li key={file.id}>
              <a href={`/api/company-library/${editor.id}/files/${file.id}`}>{file.name}</a>
              <button type="button" className="refresh-button" disabled={pending}
                onClick={() => void removeFile(file)}>Ta bort fil</button>
            </li>)}
            {files.map((file, index) => <li key={`${file.name}-${index}`}>
              <span>{file.name} · Väntar på uppladdning</span>
              <button type="button" className="refresh-button" disabled={pending}
                onClick={() => setFiles(current => current.filter((_, position) => position !== index))}>Ta bort val</button>
            </li>)}
          </ul>}
          <label><input type="checkbox" checked={editor.approved} disabled={pending}
            onChange={event => setEditor({ ...editor, approved: event.target.checked })} /> Godkänt för återanvändning</label>
          <div className="inbox-actions">
            <button type="submit" className="refresh-button" disabled={pending}>{pending ? 'Sparar…' : 'Spara underlag'}</button>
            <button type="button" className="refresh-button" disabled={pending}
              onClick={() => { setEditor(null); setMessage(''); }}>Avbryt</button>
            {editor.id > 0 && <button type="button" className="refresh-button" disabled={pending}
              onClick={() => void remove()}>Ta bort</button>}
          </div>
        </form>
      )}
      {message && <p role="status">{message}</p>}
    </section>
  );
}
