'use client';

import { useEffect, useRef, useState } from 'react';
import type { MouseEvent } from 'react';
import { vinnovaPage } from './vinnova-links';
import { AccessGate } from './access-gate';
import { Sources } from './sources';
import { Digest } from './digest';
import { ProposalStudio } from './proposal-studio';

interface Opportunity {
  id: number;
  title: string;
  sourceName: string;
  sourceUrl: string;
  sourceReference: string | null;
  requiresSignIn?: boolean | null;
  description: string;
  deadline: string | null;
  deadlineDateOnly: boolean;
  opensAt: string | null;
  grantAmount: number | null;
  grantMinimum: number | null;
  grantCurrency: string | null;
  grantScope: string | null;
  grantIsEstimate: boolean;
  fundingRate: number | null;
  coFundingRate: number | null;
  fundingNote: string | null;
  eligibility: string | null;
  matchScore: number | null;
  reasonForMatch: string | null;
  status: string;
  createdAt: string;
}

const deadlineFormat = new Intl.DateTimeFormat('sv-SE', {
  day: 'numeric',
  month: 'short',
  year: 'numeric',
  timeZone: 'Europe/Stockholm',
});

const statuses = {
  New: 'Ogranskad',
  Pursue: 'Intressant',
  SeekingPartner: 'Söker partner',
  Applying: 'Ansöker',
  Skip: 'Avstår',
} as const;
type OpportunityStatus = keyof typeof statuses;
const statusOptions = Object.keys(statuses) as OpportunityStatus[];

const matchRanges = [
  { value: 'high', label: '70–100 %', minimum: 70, maximum: 100 },
  { value: 'medium', label: '50–69 %', minimum: 50, maximum: 69 },
  { value: 'low', label: '25–49 %', minimum: 25, maximum: 49 },
  { value: 'positive', label: '1–24 %', minimum: 1, maximum: 24 },
  { value: 'zero', label: '0 %', minimum: 0, maximum: 0 },
] as const;
type MatchRange = typeof matchRanges[number];

function isInMatchRange(score: number | null, range: MatchRange) {
  if (score === null) return false;
  // Follow the displayed whole-percent score and keep positive scores below 1% in their own band.
  const percent = score > 0 ? Math.max(1, Math.round(score)) : 0;
  return percent >= range.minimum && percent <= range.maximum;
}

function workflowStatus(value: string): OpportunityStatus {
  return statusOptions.find(status => status === value) ?? 'New';
}

function isNewlyFound(createdAt: string) {
  const age = Date.now() - new Date(createdAt).getTime();
  return age >= 0 && age < 7 * 24 * 60 * 60 * 1000;
}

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

const moneyFormat = new Intl.NumberFormat('sv-SE', { notation: 'compact', maximumFractionDigits: 2 });
const percentFormat = new Intl.NumberFormat('sv-SE', { maximumFractionDigits: 2 });

function grantAmount(opportunity: Opportunity) {
  const { grantAmount: amount, grantMinimum, grantCurrency, grantIsEstimate } = opportunity;
  if (amount == null || !grantCurrency) return null;
  const maximum = moneyFormat.format(amount);
  const range = grantMinimum != null && grantMinimum < amount
    ? `${moneyFormat.format(grantMinimum)}–${maximum}` : maximum;
  return `${grantIsEstimate ? 'Indikativt' : 'Upp till'} ${range} ${grantCurrency}`;
}

function FundingSummary({ opportunity }: { opportunity: Opportunity }) {
  const amount = grantAmount(opportunity);
  const own = opportunity.coFundingRate;
  return (
    <div className="funding-summary">
      {amount && <strong>{amount}</strong>}
      {amount && opportunity.grantScope && <span>{opportunity.grantScope}</span>}
      {own != null && <span>Minst {percentFormat.format(own)} % medfinansiering</span>}
      {!amount && own == null && <span>Se villkor</span>}
    </div>
  );
}

function OpportunityDetails({ opportunity, onClose, onStatusSaved, onStartProposal }: {
  opportunity: Opportunity;
  onClose: () => void;
  onStatusSaved: (id: number, status: OpportunityStatus) => void;
  onStartProposal: (id: number) => void;
}) {
  const dialog = useRef<HTMLDialogElement>(null);
  const pointerStartedOnBackdrop = useRef(false);
  const [requirements, setRequirements] = useState<{
    eligibility: string | null;
    scope: string | null;
    funding: string | null;
    formal: string[];
    publicUrl: string | null;
  } | null>(null);
  const [requirementsDone, setRequirementsDone] = useState(false);
  const [savingStatus, setSavingStatus] = useState(false);
  const [statusMessage, setStatusMessage] = useState('');
  const source = sourceLink(opportunity.sourceUrl);
  const isVinnovaData = source?.hostname === 'data.vinnova.se';
  const publicPage = requirements?.publicUrl ?? (isVinnovaData ? vinnovaPage(source) : source?.href);

  useEffect(() => {
    dialog.current?.showModal();
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    fetch(`/api/opportunities/${opportunity.id}/requirements`, { signal: controller.signal, cache: 'no-store' })
      .then(async response => {
        if (response.ok && !controller.signal.aborted) setRequirements(await response.json());
      })
      .catch(() => undefined)
      .finally(() => { if (!controller.signal.aborted) setRequirementsDone(true); });
    return () => controller.abort();
  }, [opportunity.id]);

  function isBackdrop(event: MouseEvent<HTMLDialogElement>) {
    if (event.target !== event.currentTarget) return false;
    const bounds = event.currentTarget.getBoundingClientRect();
    return event.clientX < bounds.left || event.clientX >= bounds.right ||
      event.clientY < bounds.top || event.clientY >= bounds.bottom;
  }

  async function saveStatus(status: OpportunityStatus) {
    setSavingStatus(true);
    setStatusMessage('');
    try {
      const response = await fetch(`/api/opportunities/${opportunity.id}/status`, {
        method: 'PATCH',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ status }),
      });
      if (!response.ok) throw new Error();
      onStatusSaved(opportunity.id, status);
      setStatusMessage('Status sparad.');
    } catch {
      setStatusMessage('Status kunde inte sparas. Försök igen.');
    } finally {
      setSavingStatus(false);
    }
  }

  return (
    <dialog
      ref={dialog}
      className="opportunity-details"
      aria-labelledby="opportunity-title"
      onClose={onClose}
      onPointerDown={event => { pointerStartedOnBackdrop.current = isBackdrop(event); }}
      onClick={event => {
        if (pointerStartedOnBackdrop.current && isBackdrop(event)) event.currentTarget.close();
        pointerStartedOnBackdrop.current = false;
      }}
    >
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
            <dd>{opportunity.deadline
              ? <Deadline value={opportunity.deadline} withTime={!opportunity.deadlineDateOnly} />
              : 'Ej angiven'}</dd>
          </div>
          <div>
            <dt>Matchning</dt>
            <dd>{opportunity.matchScore === null ? '–' : `${Math.round(opportunity.matchScore)} %`}</dd>
          </div>
          <div>
            <dt><label htmlFor="opportunity-status">Status</label></dt>
            <dd>
              <select id="opportunity-status" className="refresh-button status-select"
                value={workflowStatus(opportunity.status)} disabled={savingStatus}
                aria-describedby={statusMessage ? 'status-feedback' : undefined}
                onChange={event => void saveStatus(workflowStatus(event.target.value))}>
                {statusOptions.map(status => <option key={status} value={status}>{statuses[status]}</option>)}
              </select>
              <span id="status-feedback" className="status-feedback" role="status">{statusMessage}</span>
            </dd>
          </div>
        </dl>
        <div className="details-actions">
          <button type="button" className="refresh-button details-primary" onClick={() => onStartProposal(opportunity.id)}>
            Öppna i Förslagsverkstad
          </button>
          {publicPage && (
            <a className="details-link" href={publicPage} target="_blank" rel="noopener noreferrer">
              {isVinnovaData ? 'Öppna hos Vinnova' : opportunity.requiresSignIn
                ? 'Öppna hos källan (inloggning krävs)' : 'Öppna utlysningen hos källan'}
              <span aria-hidden="true"> ↗</span>
            </a>
          )}
          {isVinnovaData && !publicPage && (
            <a className="details-link" href="https://www.vinnova.se/sok-finansiering/hitta-finansiering/"
              target="_blank" rel="noopener noreferrer">
              Hitta utlysningen hos Vinnova <span aria-hidden="true">↗</span>
            </a>
          )}
        </div>
        {opportunity.requiresSignIn && !publicPage && (
          <p className="details-access">Källan kräver inloggning för fullständiga detaljer.</p>
        )}
        {opportunity.reasonForMatch && (
          <section className="details-match">
            <h3>Matchningsmotivering</h3>
            <p>{opportunity.reasonForMatch}</p>
          </section>
        )}
        <div className="details-summary">
          <section className="details-panel">
            <h3>Finansiering</h3>
            <FundingSummary opportunity={opportunity} />
            {opportunity.fundingRate != null && (
              <p>Stöd upp till {percentFormat.format(opportunity.fundingRate)} % av stödberättigande kostnader.</p>
            )}
            {(opportunity.fundingNote || requirements?.funding) && (
              <p className="details-description">{opportunity.fundingNote || requirements?.funding}</p>
            )}
          </section>
          <section className="details-panel">
            <h3>Vem kan söka och vilka parter krävs?</h3>
            <p className="details-description">{opportunity.eligibility || requirements?.eligibility ||
              (opportunity.requiresSignIn ? 'Logga in hos källan för att läsa de fullständiga ansökningsvillkoren.' : null) || (!isVinnovaData || requirementsDone
              ? 'Villkoren kunde inte hämtas till detaljvyn. Läs dem hos källan.'
              : 'Hämtar ansökningsvillkor…')}</p>
            {opportunity.sourceName === 'Eureka · Eurostars' && (
              <a className="details-link" href="https://www.vinnova.se/eurostars/" target="_blank" rel="noopener noreferrer">
                Svenska villkor hos Vinnova ↗
              </a>
            )}
          </section>
        </div>
        {requirements && requirements.formal.length > 0 && (
          <section>
            <h3>Formella krav</h3>
            <ul className="formal-requirements">
              {requirements.formal.map((rule, index) => <li key={index}>{rule}</li>)}
            </ul>
          </section>
        )}
        <section>
          <h3>Om utlysningen</h3>
          <p className="details-description">{opportunity.description?.trim() || requirements?.scope || 'Källan har ingen beskrivning.'}</p>
        </section>
      </div>
    </dialog>
  );
}

async function fetchOpportunities(signal?: AbortSignal): Promise<Opportunity[]> {
  const response = await fetch('/api/opportunities', { cache: 'no-store', signal });
  if (!response.ok) throw new Error('Opportunity request failed');
  const data = await response.json();
  if (!Array.isArray(data)) throw new Error('Invalid opportunity response');
  return data;
}

function OpportunityTable({ opportunities, label, onSelect, sort, onSort }: {
  opportunities: Opportunity[];
  label: string;
  onSelect: (opportunity: Opportunity) => void;
  sort: { key: string; dir: 'asc' | 'desc' };
  onSort: (key: string) => void;
}) {
  function dirArrow(key: string) {
    if (sort.key !== key) return <span aria-hidden="true">⇅</span>;
    return <span aria-hidden="true">{sort.dir === 'asc' ? '↑' : '↓'}</span>;
  }

  return (
    <div className="opportunity-list">
      <table aria-label={label} role="table">
        <thead role="rowgroup">
          <tr role="row">
            <th scope="col" role="columnheader">
              <button type="button" className="sort-btn" onClick={() => onSort('title')} aria-sort={sort.key === 'title' ? (sort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>Utlysning {dirArrow('title')}</button>
            </th>
            <th scope="col" role="columnheader">
              <button type="button" className="sort-btn" onClick={() => onSort('source')} aria-sort={sort.key === 'source' ? (sort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>Källa {dirArrow('source')}</button>
            </th>
            <th scope="col" role="columnheader">
              <button type="button" className="sort-btn" onClick={() => onSort('deadline')} aria-sort={sort.key === 'deadline' ? (sort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>Sista ansökningsdag {dirArrow('deadline')}</button>
            </th>
            <th scope="col" role="columnheader">Finansiering</th>
            <th scope="col" role="columnheader">
              <button type="button" className="sort-btn" onClick={() => onSort('score')} aria-sort={sort.key === 'score' ? (sort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>Matchning {dirArrow('score')}</button>
            </th>
            <th scope="col" role="columnheader">Status</th>
          </tr>
        </thead>
        <tbody role="rowgroup">
          {opportunities.map(opportunity => {
            const score = opportunity.matchScore;

            return (
              <tr className="opportunity-row" key={opportunity.id} role="row" onClick={event => {
                event.currentTarget.querySelector('button')?.focus({ preventScroll: true });
                onSelect(opportunity);
              }}>
                <th scope="row" role="rowheader">
                  <button type="button" className="opportunity-open" aria-haspopup="dialog">
                    <span>
                      {opportunity.title}
                      {isNewlyFound(opportunity.createdAt) && <> <span className="new-opportunity">Ny</span></>}
                    </span>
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
                  {opportunity.opensAt && new Date(opportunity.opensAt).getTime() > Date.now() &&
                    <span className="opening-date">Öppnar <Deadline value={opportunity.opensAt} /></span>}
                </td>
                <td role="cell">
                  <span className="mobile-label" aria-hidden="true">Finansiering</span>
                  <FundingSummary opportunity={opportunity} />
                </td>
                <td role="cell">
                  <span className="mobile-label" aria-hidden="true">Matchning</span>
                  {score === null ? '–' : <span className="score">{score > 0 && score < .5 ? '<1' : Math.round(score)} %</span>}
                </td>
                <td role="cell">
                  <span className="mobile-label" aria-hidden="true">Status</span>
                  <span className={`status status-${workflowStatus(opportunity.status)}`}>
                    {statuses[workflowStatus(opportunity.status)]}
                  </span>
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>

  );
}

export default function Home() {
  return <AccessGate>{lock => <Portal lock={lock} />}</AccessGate>;
}

function sortOpportunities(items: Opportunity[], key: string, dir: 'asc' | 'desc'): Opportunity[] {
  const reversed = dir === 'desc' ? -1 : 1;
  return [...items].sort((a, b) => {
    let cmp = 0;
    switch (key) {
      case 'title':
        cmp = (a.title ?? '').localeCompare(b.title ?? '', 'sv', { sensitivity: 'base' });
        break;
      case 'source':
        cmp = (a.sourceName ?? '').localeCompare(b.sourceName ?? '', 'sv', { sensitivity: 'base' });
        break;
      case 'deadline': {
        const da = a.deadline ? new Date(a.deadline).getTime() : Infinity;
        const db = b.deadline ? new Date(b.deadline).getTime() : Infinity;
        cmp = da - db;
        break;
      }
      case 'score': {
        const sa = a.matchScore ?? -1;
        const sb = b.matchScore ?? -1;
        cmp = sa - sb;
        break;
      }
      default:
        cmp = 0;
    }
    return cmp * reversed;
  });
}

function fundingProgramme(item: Opportunity) {
  if (item.sourceName !== 'EU Funding & Tenders') return item.sourceName;
  if (item.sourceReference?.startsWith('cascade:')) return 'EU · Cascade funding';
  const topic = item.sourceUrl.split('/').pop() ?? '';
  if (topic.startsWith('CREA-')) return 'Creative Europe';
  if (topic.startsWith('HORIZON-EIC-')) return 'EIC';
  if (topic.startsWith('HORIZON-')) return 'Horizon Europe';
  if (topic.startsWith('DIGITAL-')) return 'Digital Europe';
  return item.sourceName;
}

function InboxMultiSelect<T extends string>({ label, groupLabel, options, selected, onChange }: {
  label: string;
  groupLabel: string;
  options: readonly { value: T; label: string }[];
  selected: readonly T[];
  onChange: (selection: T[]) => void;
}) {
  const menu = useRef<HTMLDetailsElement>(null);

  useEffect(() => {
    function closeOnOutsideClick(event: globalThis.MouseEvent) {
      const details = menu.current;
      if (details?.open && event.target instanceof Node && !details.contains(event.target)) {
        details.open = false;
      }
    }

    document.addEventListener('click', closeOnOutsideClick, true);
    return () => document.removeEventListener('click', closeOnOutsideClick, true);
  }, []);

  return (
    <details ref={menu} className="status-filter">
      <summary className="refresh-button">
        {label} · {selected.length === options.length ? 'Alla' : `${selected.length} valda`}
      </summary>
      <fieldset className="status-filter-options" aria-label={groupLabel}>
        <div className="status-filter-actions">
          <button type="button" onClick={() => onChange(options.map(option => option.value))}>Markera alla</button>
          <button type="button" onClick={() => onChange([])}>Avmarkera alla</button>
        </div>
        {options.map(({ value, label: optionLabel }) => (
          <label key={value}>
            <input type="checkbox" checked={selected.includes(value)} onChange={event => {
              onChange(event.target.checked ? [...selected, value] : selected.filter(item => item !== value));
            }} />
            {optionLabel}
          </label>
        ))}
      </fieldset>
    </details>
  );
}

function Portal({ lock }: { lock: () => void }) {
  const [tab, setTab] = useState<'inbox' | 'sources' | 'digest' | 'proposals'>('inbox');
  const [proposalCallId, setProposalCallId] = useState<number | null>(null);
  const [opportunities, setOpportunities] = useState<Opportunity[] | null>(null);
  const [error, setError] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [selected, setSelected] = useState<Opportunity | null>(null);
  const [refreshing, setRefreshing] = useState(false);
  const [refreshMessage, setRefreshMessage] = useState('');
  const [sort, setSort] = useState<{ key: string; dir: 'asc' | 'desc' }>({ key: 'score', dir: 'desc' });
  const [selectedProgrammes, setSelectedProgrammes] = useState<string[] | null>(null);
  const [visibleStatuses, setVisibleStatuses] = useState<OpportunityStatus[]>(statusOptions);
  const [selectedMatchRanges, setSelectedMatchRanges] = useState<MatchRange['value'][]>(
    () => matchRanges.map(range => range.value));
  const sortBy = (key: string) => setSort(prev =>
    prev.key === key && prev.dir === 'desc' ? { key, dir: 'asc' } : { key, dir: 'desc' });

  const programmes = Array.from(new Set([
    ...(opportunities ?? []).map(fundingProgramme), ...(selectedProgrammes ?? []),
  ])).sort((a, b) => a.localeCompare(b, 'sv'));
  const allMatchRanges = selectedMatchRanges.length === matchRanges.length;
  const activeMatchRanges = matchRanges.filter(range => selectedMatchRanges.includes(range.value));
  const visible = (opportunities ?? []).filter(item =>
    (selectedProgrammes === null || selectedProgrammes.includes(fundingProgramme(item))) &&
    visibleStatuses.includes(workflowStatus(item.status)) &&
    (allMatchRanges || activeMatchRanges.some(range => isInMatchRange(item.matchScore, range))));
  const showZeroInMainList = !allMatchRanges && selectedMatchRanges.includes('zero');
  const matched = sortOpportunities(visible.filter(item => showZeroInMainList || item.matchScore !== 0), sort.key, sort.dir);
  const unmatched = showZeroInMainList ? [] : sortOpportunities(visible.filter(item => item.matchScore === 0), sort.key, sort.dir);

  function updateStatus(id: number, status: OpportunityStatus) {
    setOpportunities(items => items?.map(item => item.id === id ? { ...item, status } : item) ?? null);
    setSelected(item => item?.id === id ? { ...item, status } : item);
  }

  useEffect(() => {
    const controller = new AbortController();

    async function loadOpportunities() {
      try {
        setOpportunities(await fetchOpportunities(controller.signal));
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

  function showInbox() {
    setTab('inbox');
    window.scrollTo(0, 0);
  }

  async function refresh() {
    setRefreshing(true);
    setRefreshMessage('');
    try {
      const response = await fetch('/api/opportunities/refresh', { method: 'POST' });
      if (response.status === 429) {
        setRefreshMessage('En sökning startades nyss. Försök igen om en stund.');
        return;
      }
      if (!response.ok) throw new Error('Refresh failed');
      const { liveImportSucceeded, failedSources } = await response.json();
      setOpportunities(await fetchOpportunities());
      setError(false);
      if (liveImportSucceeded && failedSources?.length) {
        setRefreshMessage(`Inkorgen har uppdaterats. Ofullständig hämtning från ${failedSources.join(', ')}.`);
      } else {
        setRefreshMessage(liveImportSucceeded
          ? 'Sökningen är klar. Inkorgen har uppdaterats.'
          : failedSources?.length === 0 ? 'Inga automatiska källor är aktiva.'
            : 'Ny data kunde inte hämtas. Inkorgen visar de sparade utlysningarna.');
      }
    } catch {
      setRefreshMessage('Uppdateringen kunde inte slutföras. Försök igen.');
    } finally {
      setRefreshing(false);
    }
  }

  return (
    <>
      <header className="hero">
        <div className="shell">
          <div className="masthead">
            <button type="button" className="company company-link" aria-label="3D Interactive, gå till inkorgen"
              onClick={showInbox}>
              <span className="company-symbol">
                {/* eslint-disable-next-line @next/next/no-img-element */}
                <img src="/3di-logo-symbol-grafit.svg" alt="" width="34" height="23" />
              </span>
              3D Interactive
            </button>
            <nav className="portal-nav" aria-label="Funding Radar">
              <button type="button" aria-current={tab === 'inbox' ? 'page' : undefined}
                onClick={showInbox}>Inkorg</button>
              <button type="button" aria-current={tab === 'proposals' ? 'page' : undefined}
                onClick={() => setTab('proposals')}>Förslagsverkstad</button>
              <button type="button" aria-current={tab === 'digest' ? 'page' : undefined}
                onClick={() => setTab('digest')}>Veckomejl</button>
              <button type="button" aria-current={tab === 'sources' ? 'page' : undefined}
                onClick={() => setTab('sources')}>Källor</button>
              <button type="button" onClick={lock} aria-label="Lås Funding Radar" title="Lås Funding Radar">
                <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor"
                  strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"
                  style={{ verticalAlign: 'middle' }}>
                  <rect x="5" y="10" width="14" height="11" rx="2" />
                  <path d="M8 10V7a4 4 0 0 1 8 0v3M12 14v3" />
                </svg>
              </button>
            </nav>
          </div>
          <div className="hero-content">
            <h1>Funding Radar<span className="brand-dot" aria-hidden="true" /></h1>
            <p>Utlysningar inom forskning och innovation.</p>
          </div>
        </div>
      </header>

      {tab === 'sources' && <Sources onKeywordsChanged={retry} />}
      {tab === 'digest' && <Digest />}
      <ProposalStudio opportunities={opportunities} selectedId={proposalCallId} onSelect={setProposalCallId}
        onOpenInbox={showInbox} hidden={tab !== 'proposals'} />
      <main className="shell inbox" hidden={tab !== 'inbox'}>
        <section aria-labelledby="inbox-title">
          <div className="section-heading">
            <h2 id="inbox-title">Inkorg</h2>
            <div className="inbox-actions">
              {opportunities && (
                <span className="count">
                  {visible.length} {visible.length === 1 ? 'utlysning' : 'utlysningar'}
                </span>
              )}
              {programmes.length > 0 && (
                <InboxMultiSelect label="Program och källor" groupLabel="Program och källor att visa"
                  options={programmes.map(value => ({ value, label: value }))}
                  selected={selectedProgrammes ?? programmes}
                  onChange={selection => setSelectedProgrammes(selection.length === programmes.length ? null : selection)} />
              )}
              {opportunities && opportunities.length > 0 && (
                <InboxMultiSelect label="Matchning" groupLabel="Matchningsintervall att visa"
                  options={matchRanges} selected={selectedMatchRanges} onChange={setSelectedMatchRanges} />
              )}
              {opportunities && opportunities.length > 0 && (
                <InboxMultiSelect label="Status" groupLabel="Statusar att visa"
                  options={statusOptions.map(value => ({ value, label: statuses[value] }))}
                  selected={visibleStatuses} onChange={setVisibleStatuses} />
              )}
              <button type="button" className="refresh-button" onClick={refresh}
                disabled={refreshing || (!opportunities && !error)}>
                <span aria-hidden="true">↻</span> {refreshing ? 'Söker…' : 'Uppdatera'}
              </button>
            </div>
          </div>
          <div className="refresh-message" role="status">{refreshMessage}</div>

          {error ? (
            <div className="notice" role="alert">
              <p>Utlysningarna kunde inte hämtas.</p>
              <button type="button" onClick={retry}>Försök igen</button>
            </div>
          ) : opportunities === null ? (
            <p className="notice" role="status">Hämtar utlysningar…</p>
          ) : visible.length === 0 ? (
            <p className="notice" role="status">{visibleStatuses.length === 0 && opportunities.length > 0
              ? 'Välj minst en status för att visa utlysningar.'
              : opportunities.length
              ? 'Inga utlysningar matchar de valda filtren.'
              : 'Det finns inga utlysningar i inkorgen just nu.'}</p>
          ) : (
            <>
              {matched.length > 0 ? (
                <OpportunityTable opportunities={matched} label="Utlysningar i inkorgen" onSelect={setSelected}
                  sort={sort} onSort={sortBy} />
              ) : <p className="notice">Inga utlysningar har en positiv matchning.</p>}
              {unmatched.length > 0 && (
                <details className="unmatched">
                  <summary>Utan matchning <span>{unmatched.length} · 0 %</span></summary>
                  <OpportunityTable opportunities={unmatched} label="Utlysningar utan matchning" onSelect={setSelected}
                    sort={sort} onSort={sortBy} />
                </details>
              )}
            </>
          )}
        </section>
      </main>
      {selected && <OpportunityDetails key={selected.id} opportunity={selected} onClose={() => setSelected(null)}
        onStatusSaved={updateStatus} onStartProposal={id => {
          setProposalCallId(id);
          setSelected(null);
          setTab('proposals');
          window.scrollTo(0, 0);
        }} />}
    </>
  );
}
