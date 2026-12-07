'use client';

import { useState } from 'react';

interface ProposalCall {
  id: number;
  title: string;
  sourceName: string;
  description: string;
}

export function ProposalStudio({ opportunities, selectedId, onSelect, hidden }: {
  opportunities: ProposalCall[] | null;
  selectedId: number | null;
  onSelect: (id: number | null) => void;
  hidden: boolean;
}) {
  const [drafts, setDrafts] = useState<Record<number, string>>({});
  const call = opportunities?.find(item => item.id === selectedId);
  const draft = call ? drafts[call.id] ?? '' : '';

  function download() {
    if (!call) return;
    const file = new Blob([`ÖVNINGSUTKAST – EJ FÖR INSÄNDNING\n${call.title}\n${call.sourceName}\n\n${draft}`],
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
        <label htmlFor="proposal-call"><strong>Utlysning från inkorgen</strong></label>
        <select id="proposal-call" className="refresh-button" value={call?.id ?? ''}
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
          {call.description && <p className="details-description">{call.description}</p>}
          <h4><label htmlFor="proposal-draft">Övningsutkast</label></h4>
          <textarea id="proposal-draft" value={draft} rows={8} onChange={event => {
            const value = event.target.value;
            setDrafts(current => ({ ...current, [call.id]: value }));
          }} />
          <p>Hämta utkastet för att behålla det efter att du stängt eller laddat om sidan.</p>
          <button type="button" className="refresh-button" disabled={!draft.trim()} onClick={download}>
            Hämta övningsutkast
          </button>
        </section>
      )}
    </main>
  );
}
