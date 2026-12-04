'use client';

import { useEffect, useState } from 'react';

interface Opportunity {
  id: number;
  title: string;
  sourceName: string;
  deadline: string | null;
  matchScore: number | null;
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

export default function Home() {
  const [opportunities, setOpportunities] = useState<Opportunity[] | null>(null);
  const [error, setError] = useState(false);
  const [attempt, setAttempt] = useState(0);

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
                    const deadline = opportunity.deadline ? new Date(opportunity.deadline) : null;
                    const score = opportunity.matchScore;

                    return (
                      <tr key={opportunity.id} role="row">
                        <th scope="row" role="rowheader">{opportunity.title}</th>
                        <td role="cell">
                          <span className="mobile-label" aria-hidden="true">Källa</span>
                          {opportunity.sourceName}
                        </td>
                        <td role="cell">
                          <span className="mobile-label" aria-hidden="true">Sista ansökningsdag</span>
                          {deadline && !Number.isNaN(deadline.getTime()) ? (
                            <time dateTime={deadline.toISOString()}>{deadlineFormat.format(deadline)}</time>
                          ) : '–'}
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
    </>
  );
}
