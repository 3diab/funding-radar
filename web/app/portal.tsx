'use client';

import { useEffect, useRef, useState } from 'react';
import type { MouseEvent } from 'react';
import { publicSourceLink } from './source-links';
import { Sources } from './sources';
import { Digest } from './digest';
import { ProposalStudio } from './proposal-studio';
import { ManualCallDialog } from './manual-call-dialog';
import { Deadline, deadlineFormat } from './deadline';
import { GuestInvitations } from './guest-invitations';
import { SupplementEvidence, type Supplement } from './supplement-evidence';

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
  collaborationFacts: string | null;
  matchScore: number | null;
  reasonForMatch: string | null;
  status: string;
  createdAt: string;
}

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

function collaboration(facts: string | null): { format: string; detail?: string; source?: string } | null {
  if (!facts) return null;
  try {
    return JSON.parse(facts);
  } catch {
    return null;
  }
}

function CollaborationBadge({ facts }: { facts: string | null }) {
  const info = collaboration(facts);
  const label = info?.format === 'solo' ? 'Kan sökas ensam' : info?.format === 'partner' ? 'Partner krävs' : null;
  if (!label || !info) return null;
  return <span className={info.format === 'solo' ? 'collab-badge collab-solo' : 'collab-badge collab-partner'}>{label}</span>;
}

function CollaborationFacts({ facts }: { facts: string | null }) {
  const info = collaboration(facts);
  const label = info?.format === 'solo' ? 'Kan sökas ensam.' : info?.format === 'partner' ? 'Partner krävs.' : null;
  if (!label || !info) return null;
  const source = publicSourceLink(info.source);
  return (
    <p className="details-description">
      <strong>{label}</strong>{info.detail ? ` ${info.detail}.` : ''}
      {source ? <> <a className="details-link" href={source} target="_blank" rel="noopener noreferrer">Källa ↗</a></>
        : info.source && <> · Källa: {info.source}</>}
    </p>
  );
}

// Inbox filters survive reloads: read once after mount, then write every change.
// The first write is skipped so the stored view is not overwritten before it is read.
function useStoredState<T>(key: string, initial: T) {
  const [value, setValue] = useState<T>(initial);
  const first = useRef(true);
  useEffect(() => {
    try {
      const raw = localStorage.getItem(key);
      if (raw !== null) setValue(JSON.parse(raw) as T);
    } catch { /* private mode or corrupt entry: keep defaults */ }
  }, [key]);
  useEffect(() => {
    if (first.current) { first.current = false; return; }
    try {
      localStorage.setItem(key, JSON.stringify(value));
    } catch { /* private mode */ }
  }, [key, value]);
  return [value, setValue] as const;
}

const moneyFormat = new Intl.NumberFormat('sv-SE', { notation: 'compact', maximumFractionDigits: 2 });
const percentFormat = new Intl.NumberFormat('sv-SE', { maximumFractionDigits: 2 });

function grantAmount(opportunity: Opportunity) {
  const { grantAmount: amount, grantMinimum, grantCurrency, grantIsEstimate } = opportunity;
  if (!grantCurrency) return null;
  if (amount == null) return grantMinimum == null ? null : `Från ${moneyFormat.format(grantMinimum)} ${grantCurrency}`;
  const maximum = moneyFormat.format(amount);
  if (grantMinimum != null && grantMinimum <= amount) {
    const range = grantMinimum < amount ? `${moneyFormat.format(grantMinimum)}–${maximum}` : maximum;
    return `${grantIsEstimate ? 'Indikativt ' : ''}${range} ${grantCurrency}`;
  }
  return `${grantIsEstimate ? 'Indikativt' : 'Upp till'} ${maximum} ${grantCurrency}`;
}

function FundingSummary({ opportunity, showAmount = true }: { opportunity: Opportunity; showAmount?: boolean }) {
  const amount = showAmount ? grantAmount(opportunity) : null;
  const own = opportunity.coFundingRate;
  return (
    <div className="funding-summary">
      {amount && <strong>{amount}</strong>}
      {amount && opportunity.grantScope && <span>{opportunity.grantScope}</span>}
      {!showAmount && opportunity.fundingRate != null &&
        <span>Upp till {percentFormat.format(opportunity.fundingRate)} % stöd</span>}
      {own != null && <span>Minst {percentFormat.format(own)} % medfinansiering</span>}
      {!amount && own == null && (showAmount || opportunity.fundingRate == null) && <span>Se villkor</span>}
    </div>
  );
}

function OpportunityDetails({ opportunity, onClose, onStatusSaved, onStartProposal, guest }: {
  opportunity: Opportunity;
  onClose: () => void;
  onStatusSaved: (id: number, status: OpportunityStatus) => void;
  onStartProposal: (id: number) => void;
  guest: boolean;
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
  const [supplements, setSupplements] = useState<Supplement[]>([]);
  const [savingStatus, setSavingStatus] = useState(false);
  const [statusMessage, setStatusMessage] = useState('');
  const isVinnovaData = /^https?:\/\/data\.vinnova\.se\//i.test(opportunity.sourceUrl);
  const publicPage = publicSourceLink(requirements?.publicUrl) ?? publicSourceLink(opportunity.sourceUrl);

  useEffect(() => {
    const controller = new AbortController();
    fetch(`/api/${guest ? 'guest/' : ''}opportunities/${opportunity.id}/supplements`, { signal: controller.signal, cache: 'no-store' })
      .then(async response => {
        if (response.ok) setSupplements(await response.json());
      })
      .catch(() => { /* offline: the list stays empty */ });
    return () => controller.abort();
  }, [opportunity.id, guest]);

  useEffect(() => {
    dialog.current?.showModal();
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    fetch(`/api/${guest ? 'guest/' : ''}opportunities/${opportunity.id}/requirements`, { signal: controller.signal, cache: 'no-store' })
      .then(async response => {
        if (response.ok && !controller.signal.aborted) setRequirements(await response.json());
      })
      .catch(() => undefined)
      .finally(() => { if (!controller.signal.aborted) setRequirementsDone(true); });
    return () => controller.abort();
  }, [opportunity.id, guest]);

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
          {!guest && <><div>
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
          </div></>}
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
            <CollaborationFacts facts={opportunity.collaborationFacts} />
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
        {supplements.length > 0 && <section>
          <h3>Kompletterande underlag</h3>
          <ul className="details-supplements">
            {supplements.map(item => <li key={item.id}><SupplementEvidence item={item} /></li>)}
          </ul>
        </section>}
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

async function fetchOpportunities(signal?: AbortSignal, guest = false): Promise<Opportunity[]> {
  const response = await fetch(guest ? '/api/guest/opportunities' : '/api/opportunities', { cache: 'no-store', signal });
  if (!response.ok) throw new Error('Opportunity request failed');
  const data = await response.json();
  if (!Array.isArray(data)) throw new Error('Invalid opportunity response');
  return guest ? data.map(item => ({
    ...item, sourceReference: null, reasonForMatch: null, matchScore: null, status: 'New', createdAt: '',
  })) : data;
}

function OpportunityTable({ opportunities, label, onSelect, sort, onSort, selected, onToggle, onToggleAll, guest }: {
  opportunities: Opportunity[];
  label: string;
  onSelect: (opportunity: Opportunity) => void;
  sort: { key: string; dir: 'asc' | 'desc' };
  onSort: (key: string) => void;
  selected?: number[];
  onToggle?: (id: number) => void;
  onToggleAll?: (ids: number[]) => void;
  guest?: boolean;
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
            {onToggle && <th scope="col" role="columnheader" className="select-col">
              <input type="checkbox" aria-label={`Välj alla rader i ${label}`}
                checked={opportunities.length > 0 && opportunities.every(item => selected?.includes(item.id))}
                onChange={() => onToggleAll?.(opportunities.map(item => item.id))} />
            </th>}
            <th scope="col" role="columnheader">
              <button type="button" className="sort-btn" onClick={() => onSort('title')} aria-sort={sort.key === 'title' ? (sort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>Utlysning {dirArrow('title')}</button>
            </th>
            <th scope="col" role="columnheader">
              <button type="button" className="sort-btn" onClick={() => onSort('source')} aria-sort={sort.key === 'source' ? (sort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>Källa {dirArrow('source')}</button>
            </th>
            <th scope="col" role="columnheader">
              <button type="button" className="sort-btn" onClick={() => onSort('deadline')} aria-sort={sort.key === 'deadline' ? (sort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>Sista ansökningsdag {dirArrow('deadline')}</button>
            </th>
            <th scope="col" role="columnheader">Bidragsbelopp</th>
            <th scope="col" role="columnheader">Finansiering</th>
            {!guest && <><th scope="col" role="columnheader">
              <button type="button" className="sort-btn" onClick={() => onSort('score')} aria-sort={sort.key === 'score' ? (sort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>Matchning {dirArrow('score')}</button>
            </th>
            <th scope="col" role="columnheader">Status</th></>}
          </tr>
        </thead>
        <tbody role="rowgroup">
          {opportunities.map(opportunity => {
            const score = opportunity.matchScore;
            const band = matchRanges.find(range => isInMatchRange(score, range));
            const amount = grantAmount(opportunity);

            return (
              <tr className="opportunity-row" key={opportunity.id} role="row" onClick={event => {
                event.currentTarget.querySelector('button')?.focus({ preventScroll: true });
                onSelect(opportunity);
              }}>
                {onToggle && <td role="cell" className="select-col" onClick={event => event.stopPropagation()}>
                  <input type="checkbox" aria-label={`Välj ${opportunity.title}`}
                    checked={selected?.includes(opportunity.id) ?? false}
                    onChange={() => onToggle(opportunity.id)} />
                </td>}
                <th scope="row" role="rowheader">
                  <button type="button" className="opportunity-open" aria-haspopup="dialog">
                    <span>
                      {opportunity.title}
                      {isNewlyFound(opportunity.createdAt) && <> <span className="new-opportunity">Ny</span></>}
                    </span>
                    <span aria-hidden="true" className="opportunity-arrow">→</span>
                  </button>
                  <CollaborationBadge facts={opportunity.collaborationFacts} />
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
                  <span className="mobile-label" aria-hidden="true">Bidragsbelopp</span>
                  <div className="funding-summary">
                    {amount ? <strong>{amount}</strong> : <span>Ej angivet</span>}
                    {amount && opportunity.grantScope && <span>{opportunity.grantScope}</span>}
                  </div>
                </td>
                <td role="cell">
                  <span className="mobile-label" aria-hidden="true">Finansiering</span>
                  <FundingSummary opportunity={opportunity} showAmount={false} />
                </td>
                {!guest && <><td role="cell">
                  <span className="mobile-label" aria-hidden="true">Matchning</span>
                  {score === null ? '–' : <span className={`status score score-${band?.value ?? 'zero'}`}>
                    {score > 0 && score < .5 ? '<1' : Math.round(score)} %
                  </span>}
                </td>
                <td role="cell">
                  <span className="mobile-label" aria-hidden="true">Status</span>
                  <span className={`status status-${workflowStatus(opportunity.status)}`}>
                    {statuses[workflowStatus(opportunity.status)]}
                  </span>
                </td></>}
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>

  );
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

export function Portal({ lock, guestsEnabled = false, guest = false }: {
  lock: () => void; guestsEnabled?: boolean; guest?: boolean;
}) {
  const [tab, setTab] = useState<'inbox' | 'admin' | 'proposals'>('inbox');
  const [adminTab, setAdminTab] = useState<'digest' | 'sources' | 'guests'>('digest');
  const adminSection = adminTab === 'guests' && !guestsEnabled ? 'digest' : adminTab;
  const [proposalCallId, setProposalCallId] = useState<number | null>(null);
  const [opportunities, setOpportunities] = useState<Opportunity[] | null>(null);
  const [error, setError] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [selected, setSelected] = useState<Opportunity | null>(null);
  const [addingCall, setAddingCall] = useState(false);
  const [refreshing, setRefreshing] = useState(false);
  const [refreshMessage, setRefreshMessage] = useState('');
  const [sort, setSort] = useState<{ key: string; dir: 'asc' | 'desc' }>(guest
    ? { key: 'deadline', dir: 'asc' } : { key: 'score', dir: 'desc' });
  const [selectedProgrammes, setSelectedProgrammes] = useStoredState<string[] | null>(
    guest ? 'fr.guest.programmes' : 'fr.programmes', null);
  const [visibleStatuses, setVisibleStatuses] = useStoredState<OpportunityStatus[]>(
    guest ? 'fr.guest.statuses' : 'fr.statuses', statusOptions);
  const [selectedMatchRanges, setSelectedMatchRanges] = useStoredState<MatchRange['value'][]>(
    guest ? 'fr.guest.match' : 'fr.match', matchRanges.map(range => range.value));
  const [query, setQuery] = useState('');
  const [selectedIds, setSelectedIds] = useState<number[]>([]);
  const [bulkStatus, setBulkStatus] = useState<OpportunityStatus>('Pursue');
  const [bulkPending, setBulkPending] = useState(false);
  const [bulkMessage, setBulkMessage] = useState('');
  const sortBy = (key: string) => setSort(prev =>
    prev.key === key && prev.dir === 'desc' ? { key, dir: 'asc' } : { key, dir: 'desc' });

  const programmes = Array.from(new Set([
    ...(opportunities ?? []).map(fundingProgramme), ...(selectedProgrammes ?? []),
  ])).sort((a, b) => a.localeCompare(b, 'sv'));
  const allMatchRanges = selectedMatchRanges.length === matchRanges.length;
  const activeMatchRanges = matchRanges.filter(range => selectedMatchRanges.includes(range.value));
  const needle = query.trim().toLowerCase();
  const visible = (opportunities ?? []).filter(item =>
    (needle === '' || `${item.title} ${item.sourceName} ${item.description}`.toLowerCase().includes(needle)) &&
    (selectedProgrammes === null || selectedProgrammes.includes(fundingProgramme(item))) &&
    (guest || (visibleStatuses.includes(workflowStatus(item.status)) &&
      (allMatchRanges || activeMatchRanges.some(range => isInMatchRange(item.matchScore, range))))));
  const showZeroInMainList = !allMatchRanges && selectedMatchRanges.includes('zero');
  const matched = sortOpportunities(visible.filter(item => showZeroInMainList || item.matchScore !== 0), sort.key, sort.dir);
  const unmatched = showZeroInMainList ? [] : sortOpportunities(visible.filter(item => item.matchScore === 0), sort.key, sort.dir);

  function updateStatus(id: number, status: OpportunityStatus) {
    setOpportunities(items => items?.map(item => item.id === id ? { ...item, status } : item) ?? null);
    setSelected(item => item?.id === id ? { ...item, status } : item);
  }

  function toggleId(id: number) {
    setSelectedIds(current => current.includes(id) ? current.filter(item => item !== id) : [...current, id]);
  }

  function toggleAll(ids: number[]) {
    setSelectedIds(current => ids.every(id => current.includes(id))
      ? current.filter(id => !ids.includes(id))
      : [...current, ...ids.filter(id => !current.includes(id))]);
  }

  async function applyBulk() {
    if (selectedIds.length === 0 || bulkPending) return;
    setBulkPending(true);
    setBulkMessage('');
    try {
      const results = await Promise.all(selectedIds.map(id =>
        fetch(`/api/opportunities/${id}/status`, {
          method: 'PATCH',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ status: bulkStatus }),
        }).then(response => ({ id, ok: response.ok }))));
      const failed = results.filter(result => !result.ok);
      for (const result of results.filter(result => result.ok)) updateStatus(result.id, bulkStatus);
      setSelectedIds([]);
      setBulkMessage(failed.length === 0
        ? `Status "${statuses[bulkStatus]}" sattes på ${results.length} utlysningar.`
        : `Status sattes på ${results.length - failed.length} av ${results.length} utlysningar.`);
    } finally {
      setBulkPending(false);
    }
  }

  function exportCsv() {
    const escape = (value: string) => `"${value.replaceAll('"', '""')}"`;
    const rows = visible.map(item => [
      item.title, item.sourceName, fundingProgramme(item),
      item.deadline ? deadlineFormat.format(new Date(item.deadline)) : '',
      item.grantAmount === null ? '' : String(item.grantAmount), item.grantCurrency ?? '',
      ...(guest ? [] : [item.matchScore === null ? '' : String(Math.round(item.matchScore)),
        statuses[workflowStatus(item.status)]]),
      publicSourceLink(item.sourceUrl) ?? '',
    ]);
    const csv = '\uFEFF' + [
      ['Titel', 'Källa', 'Program', 'Sista ansökan', 'Belopp', 'Valuta',
        ...(guest ? [] : ['Matchning %', 'Status']), 'URL'].map(escape).join(';'),
      ...rows.map(row => row.map(escape).join(';')),
    ].join('\r\n');
    const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = `inkorg-${new Date().toISOString().slice(0, 10)}.csv`;
    link.click();
    URL.revokeObjectURL(url);
  }

  useEffect(() => {
    const controller = new AbortController();

    async function loadOpportunities() {
      try {
        setOpportunities(await fetchOpportunities(controller.signal, guest));
      } catch {
        if (!controller.signal.aborted) setError(true);
      }
    }

    void loadOpportunities();
    return () => controller.abort();
  }, [attempt, guest]);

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
        setRefreshMessage(`Utlysningarna har uppdaterats. Ofullständig hämtning från ${failedSources.join(', ')}.`);
      } else {
        setRefreshMessage(liveImportSucceeded
          ? 'Sökningen är klar. Utlysningarna har uppdaterats.'
          : failedSources?.length === 0 ? 'Inga automatiska källor är aktiva.'
            : 'Ny data kunde inte hämtas. De sparade utlysningarna visas.');
      }
    } catch {
      setRefreshMessage('Uppdateringen kunde inte slutföras. Försök igen.');
    } finally {
      setRefreshing(false);
    }
  }

  return (
    <>
      <header className="portal-header">
        <div className="shell">
          <div className="masthead">
            <div className="masthead-brand">
              <button type="button" className="company company-link" aria-label="3D Interactive, visa utlysningar"
                onClick={showInbox}>
                <span className="company-symbol">
                  {/* eslint-disable-next-line @next/next/no-img-element */}
                  <img src="/3di-logo-symbol-grafit.svg" alt="" width="34" height="23" />
                </span>
                3D Interactive
              </button>
              <h1>Funding Radar<span className="brand-dot" aria-hidden="true" /></h1>
              {guest && <span>Gäst</span>}
            </div>
            <nav className="portal-nav" aria-label="Funding Radar">
              <button type="button" aria-current={tab === 'inbox' ? 'page' : undefined}
                onClick={showInbox}>Calls</button>
              <button type="button" aria-current={tab === 'proposals' ? 'page' : undefined}
                onClick={() => setTab('proposals')}>Förslagsverkstad</button>
              {!guest && <button type="button" aria-current={tab === 'admin' ? 'page' : undefined}
                onClick={() => setTab('admin')}>Admin</button>}
              <button type="button" onClick={lock} aria-label={guest ? 'Logga ut som gäst' : 'Lås Funding Radar'}
                title={guest ? 'Logga ut som gäst' : 'Lås Funding Radar'}>
                <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor"
                  strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"
                  style={{ verticalAlign: 'middle' }}>
                  <rect x="5" y="10" width="14" height="11" rx="2" />
                  <path d="M8 10V7a4 4 0 0 1 8 0v3M12 14v3" />
                </svg>
              </button>
            </nav>
          </div>
        </div>
      </header>

      {!guest && tab === 'admin' && <main className="shell inbox admin-panel" aria-labelledby="admin-title">
        <div className="section-heading"><h2 id="admin-title">Admin</h2></div>
        <nav className="admin-nav" aria-label="Administrationsvyer">
          <button type="button" className="refresh-button" aria-pressed={adminSection === 'digest'}
            onClick={() => setAdminTab('digest')}>Veckomejl</button>
          <button type="button" className="refresh-button" aria-pressed={adminSection === 'sources'}
            onClick={() => setAdminTab('sources')}>Källor</button>
          {guestsEnabled && <button type="button" className="refresh-button" aria-pressed={adminSection === 'guests'}
            onClick={() => setAdminTab('guests')}>Gäster</button>}
        </nav>
        {adminSection === 'digest' && <Digest />}
        {adminSection === 'sources' && <Sources onKeywordsChanged={retry} />}
        {adminSection === 'guests' && <GuestInvitations />}
      </main>}
      <ProposalStudio opportunities={opportunities} selectedId={proposalCallId} onSelect={setProposalCallId}
        onOpenInbox={showInbox} guest={guest} hidden={tab !== 'proposals'} />
      <main className="shell inbox" hidden={tab !== 'inbox'}>
        <section aria-labelledby="inbox-title">
          <div className="calls-toolbar">
            <div className="calls-toolbar-heading">
              <div className="calls-title">
                <h2 id="inbox-title">Calls</h2>
                {opportunities && (
                  <span className="count">
                    {visible.length} {visible.length === 1 ? 'utlysning' : 'utlysningar'}
                  </span>
                )}
              </div>
              <input className="inbox-search" type="search" value={query} placeholder="Sök bland utlysningar…"
                aria-label="Sök bland utlysningar" onChange={event => setQuery(event.target.value)} />
            </div>
            <div className="calls-toolbar-controls">
              <div className="calls-filters" role="group" aria-label="Filter">
                {programmes.length > 0 && (
                  <InboxMultiSelect label="Program och källor" groupLabel="Program och källor att visa"
                    options={programmes.map(value => ({ value, label: value }))}
                    selected={selectedProgrammes ?? programmes}
                    onChange={selection => setSelectedProgrammes(selection.length === programmes.length ? null : selection)} />
                )}
                {!guest && opportunities && opportunities.length > 0 && <>
                  <InboxMultiSelect label="Matchning" groupLabel="Matchningsintervall att visa"
                    options={matchRanges} selected={selectedMatchRanges} onChange={setSelectedMatchRanges} />
                  <InboxMultiSelect label="Status" groupLabel="Statusar att visa"
                    options={statusOptions.map(value => ({ value, label: statuses[value] }))}
                    selected={visibleStatuses} onChange={setVisibleStatuses} />
                </>}
                <button type="button" className="refresh-button calls-reset" onClick={() => {
                  setSelectedProgrammes(null);
                  if (!guest) {
                    setVisibleStatuses(statusOptions);
                    setSelectedMatchRanges(matchRanges.map(range => range.value));
                  }
                }}>
                  Återställ filter
                </button>
              </div>
              <div className="calls-actions" role="group" aria-label="Åtgärder">
                <button type="button" className="refresh-button" onClick={guest ? retry : refresh}
                  disabled={refreshing || (!opportunities && !error)}>
                  <span aria-hidden="true">↻</span> {refreshing ? 'Söker…' : 'Uppdatera'}
                </button>
                {opportunities && opportunities.length > 0 && (
                  <button type="button" className="refresh-button" onClick={exportCsv} disabled={visible.length === 0}>
                    Exportera CSV
                  </button>
                )}
                {!guest && <button type="button" className="refresh-button calls-add" onClick={() => setAddingCall(true)}>
                  + Lägg till utlysning
                </button>}
              </div>
            </div>
          </div>
          <div className="refresh-message" role="status">{refreshMessage}</div>
          {selectedIds.length > 0 && (
            <div className="inbox-bulk" role="region" aria-label="Massändring av status">
              <span className="inbox-bulk-count">{selectedIds.length} valda</span>
              <select className="refresh-button status-select" value={bulkStatus} aria-label="Nytt status"
                onChange={event => setBulkStatus(event.target.value as OpportunityStatus)}>
                {statusOptions.map(value => <option key={value} value={value}>{statuses[value]}</option>)}
              </select>
              <button type="button" className="refresh-button" onClick={() => void applyBulk()} disabled={bulkPending}>
                {bulkPending ? 'Sätter…' : 'Sätt status'}
              </button>
              <button type="button" className="refresh-button" onClick={() => setSelectedIds([])} disabled={bulkPending}>Rensa val</button>
            </div>
          )}
          {!!bulkMessage && <div className="refresh-message" role="status">{bulkMessage}</div>}

          {error ? (
            <div className="notice" role="alert">
              <p>Utlysningarna kunde inte hämtas.</p>
              <button type="button" onClick={retry}>Försök igen</button>
            </div>
          ) : opportunities === null ? (
            <p className="notice" role="status">Hämtar utlysningar…</p>
          ) : visible.length === 0 ? (
            <p className="notice" role="status">{!guest && visibleStatuses.length === 0 && opportunities.length > 0
              ? 'Välj minst en status för att visa utlysningar.'
              : opportunities.length
              ? 'Inga utlysningar matchar de valda filtren.'
              : 'Det finns inga utlysningar just nu.'}</p>
          ) : (
            <>
              {matched.length > 0 ? (
                <OpportunityTable opportunities={matched} label="Utlysningar i Calls" onSelect={setSelected}
                  sort={sort} onSort={sortBy} guest={guest} selected={selectedIds}
                  onToggle={guest ? undefined : toggleId} onToggleAll={guest ? undefined : toggleAll} />
              ) : <p className="notice">Inga utlysningar har en positiv matchning.</p>}
              {unmatched.length > 0 && (
                <details className="unmatched">
                  <summary>Utan matchning <span>{unmatched.length} · 0 %</span></summary>
                  <OpportunityTable opportunities={unmatched} label="Utlysningar utan matchning" onSelect={setSelected}
                    sort={sort} onSort={sortBy} selected={selectedIds} onToggle={toggleId} onToggleAll={toggleAll} />
                </details>
              )}
            </>
          )}
        </section>
      </main>
      {selected && <OpportunityDetails key={selected.id} opportunity={selected} guest={guest} onClose={() => setSelected(null)}
        onStatusSaved={updateStatus} onStartProposal={id => {
          setProposalCallId(id);
          setSelected(null);
          setTab('proposals');
          window.scrollTo(0, 0);
        }} />}
      {addingCall && <ManualCallDialog onClose={() => setAddingCall(false)} onCreated={id => {
        setAddingCall(false);
        setProposalCallId(id);
        setTab('proposals');
        setAttempt(previous => previous + 1);
        window.scrollTo(0, 0);
      }} />}
    </>
  );
}
