'use client';

import { FormEvent, useEffect, useState } from 'react';
import { Keywords } from './keywords';
import { PublicSourceAnchor } from './public-source-anchor';

interface FundingSource {
  id: number;
  name: string;
  url: string;
  kind: string;
  lastCheckedAt?: string | null;
  scanStatus?: string | null;
}

const sourceKinds: Record<string, string> = {
  vinnova: 'Automatisk bevakning',
  eu: 'Automatisk bevakning',
  eurostars: 'Automatisk bevakning',
  formas: 'Automatisk bevakning',
  funding: 'Finansiering',
  event: 'Hackathon eller game jam',
  partner: 'Forsknings- eller samverkanspartner',
  reference: 'Övrig källa',
};

const scanStatuses: Record<string, string> = {
  checked: 'Automatisk kontroll slutförd',
  'needs-link': 'Ingen läsbar utlysningslista hittades. Prova en mer specifik länk.',
  unavailable: 'Källan kunde inte hämtas vid senaste försöket.',
  degraded: 'Primärkällan svarade inte. Senaste kontrollen läste sidan som reservläsning.',
};

async function listSources(signal?: AbortSignal): Promise<FundingSource[]> {
  const response = await fetch('/api/sources', { cache: 'no-store', signal });
  if (!response.ok) throw new Error('Källorna kunde inte hämtas.');
  return response.json();
}

export function Sources({ onKeywordsChanged }: { onKeywordsChanged: () => void }) {
  const [sources, setSources] = useState<FundingSource[] | null>(null);
  const [name, setName] = useState('');
  const [url, setUrl] = useState('');
  const [kind, setKind] = useState('funding');
  const [pending, setPending] = useState(false);
  const [message, setMessage] = useState('');

  useEffect(() => {
    const controller = new AbortController();
    listSources(controller.signal).then(setSources).catch(() => {
      if (!controller.signal.aborted) setMessage('Källorna kunde inte hämtas.');
    });
    return () => controller.abort();
  }, []);

  async function add(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setPending(true);
    setMessage('');
    try {
      const response = await fetch('/api/sources', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ name, url, kind }),
      });
      if (!response.ok) {
        const error = await response.json().catch(() => null);
        throw new Error(error?.message ?? 'Källan kunde inte läggas till.');
      }
      setSources(await listSources());
      setName('');
      setUrl('');
      setMessage('Källan har lagts till.');
    } catch (error) {
      setMessage(error instanceof Error ? error.message : 'Källan kunde inte läggas till.');
    } finally {
      setPending(false);
    }
  }

  async function remove(source: FundingSource) {
    setPending(true);
    setMessage('');
    try {
      const response = await fetch('/api/sources/' + source.id, { method: 'DELETE' });
      if (!response.ok) throw new Error('Källan kunde inte tas bort.');
      setSources(await listSources());
      setMessage(source.name + ' har tagits bort.');
    } catch {
      setMessage('Källan kunde inte tas bort.');
    } finally {
      setPending(false);
    }
  }

  return (
    <section aria-labelledby="admin-sources-heading">
      <div className="section-heading"><h3 id="admin-sources-heading">Källor</h3></div>
      <form className="notice source-form" onSubmit={add}>
        <label>Namn<input value={name} onChange={event => setName(event.target.value)} maxLength={120} required /></label>
        <label>Webbadress<input type="url" value={url} onChange={event => setUrl(event.target.value)}
          aria-describedby="source-link-help"
          placeholder="https://…" maxLength={2048} required /></label>
        <label>Kategori<select value={kind} onChange={event => setKind(event.target.value)}>
          <option value="funding">Finansiering</option>
          <option value="event">Hackathon eller game jam</option>
          <option value="partner">Forsknings- eller samverkanspartner</option>
          <option value="reference">Övrig källa</option>
        </select></label>
        <button type="submit" className="refresh-button" disabled={pending}>Lägg till källa</button>
      </form>
      <p id="source-link-help">Funding Radar försöker hämta utlysningar automatiskt från alla sparade källor.
        Om adressen är en startsida kan du behöva ange en mer specifik länk till utlysningslistan eller dess flöde.</p>
      <p className="refresh-message" role="status">{message}</p>
      <Keywords onChanged={onKeywordsChanged} />
      {sources && sources.length > 0 && <h4>Sparade källor</h4>}
      {sources?.length === 0 && <p className="notice">Det finns inga sparade källor.</p>}
      {sources && sources.length > 0 && (
        <ul className="notice source-list">
          {sources.map(source => (
            <li key={source.id}>
              <div>
                <PublicSourceAnchor url={source.url}>{source.name}</PublicSourceAnchor>
                <span>{sourceKinds[source.kind] ?? 'Sparad länk'}</span>
                <span>{(source.scanStatus && scanStatuses[source.scanStatus]) || 'Väntar på automatisk kontroll'}</span>
                {source.lastCheckedAt && <span>Senast kontrollerad {new Date(source.lastCheckedAt).toLocaleString('sv-SE', {
                  dateStyle: 'medium', timeStyle: 'short', timeZone: 'Europe/Stockholm',
                })}</span>}
              </div>
              <button type="button" className="refresh-button" disabled={pending}
                aria-label={'Ta bort ' + source.name} onClick={() => remove(source)}>Ta bort</button>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
