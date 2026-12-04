'use client';

import { useEffect, useRef, useState } from 'react';

interface Opportunity {
  id: number;
  title: string;
  sourceName: string;
  sourceUrl: string;
  description: string;
  deadline: string | null;
  matchScore: number | null;
  reasonForMatch: string | null;
  status: string;
}

const deadlineFormat = new Intl.DateTimeFormat('sv-SE', {
  day: 'numeric',
  month: 'short',
  year: 'numeric',
  timeZone: 'Europe/Stockholm',
});

const statuses: Record<string, string> = {
  New: 'Ny',
  Pursue: 'Följ upp',
  Skip: 'Avstå',
};

function Deadline({ value, withTime = false }: { value: string | null; withTime?: boolean }) {
  const date = value ? new Date(value) : null;
  if (!date || Number.isNaN(date.getTime())) return <>–</>;

  const time = withTime ? date.toLocaleTimeString('sv-SE', {
    hour: '2-digit',
    minute: '2-digit',
    timeZone: 'Europe/Stockholm',
  }) : null;

  return <time dateTime={date.toISOString()}>{deadlineFormat.format(date)}{time && ` kl. ${time}`}</time>;
}

function sourceLink(value: string) {
  try {
    const url = new URL(value);
    return url.protocol === 'https:' || url.protocol === 'http:' ? url : null;
  } catch {
    return null;
  }
}

function OpportunityDetails({ opportunity, onClose }: { opportunity: Opportunity; onClose: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const source = sourceLink(opportunity.sourceUrl);
  const isVinnovaData = source?.hostname === 'data.vinnova.se';

  useEffect(() => {
    dialog.current?.showModal();
  }, []);

  return (
    <dialog ref={dialog} className="opportunity-details" aria-labelledby="opportunity-title" onClose={onClose}>
      <header className="details-heading">
        <span className="details-source">{opportunity.sourceName}</span>
        <button type="button" className="details-close" autoFocus onClick={() => dialog.current?.close()}>
          Stäng
        </button>
        <h2 id="opportunity-title">{opportunity.title}</h2>
      </header>
      <div className="details-body">
        <dl className="details-facts">
          <div>
            <dt>Sista ansökningsdag</dt>
            <dd><Deadline value={opportunity.deadline} withTime /></dd>
          </div>
          <div>
            <dt>Matchning</dt>
            <dd>{opportunity.matchScore === null ? '–' : `${Math.round(opportunity.matchScore)} %`}</dd>
          </div>
          <div>
            <dt>Status</dt>
            <dd>{statuses[opportunity.status] ?? opportunity.status}</dd>
          </div>
        </dl>
        <h3>Om utlysningen</h3>
        <p className="details-description">{opportunity.description?.trim() || 'Källan har ingen beskrivning.'}</p>
        {opportunity.reasonForMatch && (
          <>
            <h3>Matchningsmotivering</h3>
            <p>{opportunity.reasonForMatch}</p>
          </>
        )}
        {source && (
          <a className="details-link" href={source.href} target="_blank" rel="noopener noreferrer">
            {isVinnovaData ? 'Öppna Vinnovas källpost (JSON)' : 'Öppna utlysningen hos källan'}
            <span aria-hidden="true"> ↗</span>
          </a>
        )}
      </div>
    </dialog>
  );
}

export default function Home() {
  const [opportunities, setOpportunities] = useState<Opportunity[] | null>(null);
  const [error, setError] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [selected, setSelected] = useState<Opportunity | null>(null);

  useEffect(() => {
    const controller = new AbortController();

    async function loadOpportunities() {
      try {
        const response = await fetch('/api/opportunities', {
          cache: 'no-store',
          signal: controller.signal,
        });
        if (!response.ok) throw new Error('Opportunity request failed');
        const data = await response.json();
        if (!Array.isArray(data)) throw new Error('Invalid opportunity response');
        setOpportunities(data);
      } catch {
        if (!controller.signal.aborted) setError(true);
      }
    }

    void loadOpportunities();
    return () => controller.abort();
  }, [attempt]);

  function retry() {
    setError(false);
    setAttempt(previous => previous + 1);
  }

  return (
    <>
      <header className="hero">
        <div className="shell">
          <div className="masthead">
            <span className="company">3D Interactive</span>
            <span className="masthead-label">Finansieringsbevakning</span>
          </div>
          <div className="hero-content">
            <h1>Funding Radar<span className="brand-dot" aria-hidden="true" /></h1>
            <p>Utlysningar inom forskning och innovation.</p>
          </div>
        </div>
      </header>

      <main className="shell inbox">
        <section aria-labelledby="inbox-title">
          <div className="section-heading">
            <h2 id="inbox-title">Inkorg</h2>
            {opportunities && (
              <span className="count">
                {opportunities.length} {opportunities.length === 1 ? 'utlysning' : 'utlysningar'}
              </span>
            )}
          </div>

          {error ? (
            <div className="notice" role="alert">
              <p>Utlysningarna kunde inte hämtas.</p>
              <button type="button" onClick={retry}>Försök igen</button>
            </div>
          ) : opportunities === null ? (
            <p className="notice" role="status">Hämtar utlysningar…</p>
          ) : opportunities.length === 0 ? (
            <p className="notice" role="status">Det finns inga utlysningar i inkorgen just nu.</p>
          ) : (
            <div className="opportunity-list">
              <table aria-labelledby="inbox-title" role="table">
                <thead role="rowgroup">
                  <tr role="row">
                    <th scope="col" role="columnheader">Utlysning</th>
                    <th scope="col" role="columnheader">Källa</th>
                    <th scope="col" role="columnheader">Sista ansökningsdag</th>
                    <th scope="col" role="columnheader">Matchning</th>
                    <th scope="col" role="columnheader">Status</th>
                  </tr>
                </thead>
                <tbody role="rowgroup">
                  {opportunities.map(opportunity => {
                    const score = opportunity.matchScore;

                    return (
                      <tr className="opportunity-row" key={opportunity.id} role="row" onClick={event => {
                        event.currentTarget.querySelector('button')?.focus({ preventScroll: true });
                        setSelected(opportunity);
                      }}>
                        <th scope="row" role="rowheader">
                          <button type="button" className="opportunity-open" aria-haspopup="dialog">
                            <span>{opportunity.title}</span>
                            <span aria-hidden="true" className="opportunity-arrow">→</span>
                          </button>
                        </th>
                        <td role="cell">
                          <span className="mobile-label" aria-hidden="true">Källa</span>
                          {opportunity.sourceName}
                        </td>
                        <td role="cell">
                          <span className="mobile-label" aria-hidden="true">Sista ansökningsdag</span>
                          <Deadline value={opportunity.deadline} />
                        </td>
                        <td role="cell">
                          <span className="mobile-label" aria-hidden="true">Matchning</span>
                          {score === null ? '–' : <span className="score">{Math.round(score)} %</span>}
                        </td>
                        <td role="cell">
                          <span className="mobile-label" aria-hidden="true">Status</span>
                          <span className="status">{statuses[opportunity.status] ?? opportunity.status}</span>
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}
        </section>
      </main>
      {selected && <OpportunityDetails opportunity={selected} onClose={() => setSelected(null)} />}
    </>
  );
}
