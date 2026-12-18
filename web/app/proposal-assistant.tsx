'use client';

import { type FormEvent, useEffect, useMemo, useRef, useState } from 'react';
import { draftText, parseDraft } from './proposal-draft-format';
import { ProposalText } from './proposal-text';

interface AttachmentSource {
  name: string;
  text: string;
  truncated: boolean;
}

export interface ChatTurn {
  question: string;
  answer: string;
  draftText?: string;
  truncated?: boolean;
  webSearched?: boolean;
  webSearchNote?: string;
  sources?: { url: string; error?: string }[];
  company?: { kind: string; title: string; url?: string }[];
  rewriteApplied?: boolean;
}

// Client-side facts about the draft at send time: the studio only replaces
// the draft when none of them disqualifies the rewrite.
export interface ReplyGuard {
  callId: number;
  excerpted: boolean;
  draftAtSend: string;
}

export interface ChatReply {
  turn: ChatTurn;
  notes: string;
  createdVersion?: number;
  guard?: ReplyGuard;
}

export interface ProposalChat {
  message: string;
  attachments: AttachmentSource[];
}

export const emptyProposalChat: ProposalChat = { message: '', attachments: [] };
const draftContextLimit = 12_000;
// Preset review prompt: decision first, then formal requirements, with the
// funder location and library evidence named for every material finding.
const goNoGoPrompt = 'Sätt upp en go/no-go-granskning av utlysningen för 3DI. Börja med beslutet: kan vi söka ensamma, eller krävs ett konsortium med visst antal, organisationstyper och länder? Ta med behörighetsvillkor, stödbelopp, stödgrad och medfinansiering. Gå sedan igenom öppning, sista ansökningsdag, hur ansökan lämnas in, obligatoriska avsnitt, sid- och teckengränser, bilagor och bedömningskriterier. Använd även kompletterande underlag som lagts till på utlysningen och ange filnamn eller länk för fynd därifrån. Ange avsnitt eller sida där det framgår och hänvisa till företagsmaterial som styrker påståenden. Markera saknade och motstridiga uppgifter och vad som behöver bekräftas. Håll ämnesrelevans och behörighet åtskilda.';

function draftExcerpt(text: string) {
  if (text.length <= draftContextLimit) return text;
  const edge = (draftContextLimit - 8) / 2;
  return text.slice(0, edge).replace(/[\uD800-\uDBFF]$/, '') + '\n[…]\n' +
    text.slice(-edge).replace(/^[\uDC00-\uDFFF]/, '');
}

async function readResult<T>(response: Response, fallback: string): Promise<T> {
  const result = await response.json().catch(() => null);
  if (!response.ok || !result) throw new Error(result?.message || fallback);
  return result;
}

// The assistant streams its reply as server-sent events: the connection stays
// alive with heartbeats while the model works, then delivers one "result" or
// "error" event. Early validation failures still answer with plain JSON.
async function readAssistantReply(response: Response, fallback: string, onDelta?: (chunk: string) => void): Promise<ChatReply> {
  const contentType = response.headers.get('content-type') ?? '';
  if (!contentType.includes('text/event-stream')) {
    const result = await response.json().catch(() => null);
    if (!response.ok || !result) throw new Error(result?.message || fallback);
    return result as ChatReply;
  }
  const reader = response.body?.getReader();
  if (!reader) throw new Error(fallback);
  const decoder = new TextDecoder();
  let buffer = '';
  let failure = '';
  let reply: ChatReply | null = null;
  const consume = (block: string) => {
    const name = /^event: (.*)$/m.exec(block)?.[1]?.trim();
    const data = /^data: ([\s\S]*)$/m.exec(block)?.[1];
    if (!name || !data) return;
    const payload = JSON.parse(data) as { message?: string; content?: string } & ChatReply;
    if (name === 'result') reply = payload;
    else if (name === 'error') failure = payload.message || fallback;
    else if (name === 'delta' && payload.content) onDelta?.(payload.content);
  };
  while (true) {
    const { done, value } = await reader.read();
    if (done) break;
    buffer += decoder.decode(value, { stream: true });
    let split = buffer.indexOf('\n\n');
    while (split >= 0) {
      const block = buffer.slice(0, split);
      buffer = buffer.slice(split + 2);
      if (!block.startsWith(':')) consume(block);
      split = buffer.indexOf('\n\n');
    }
  }
  if (reply) return reply;
  if (failure) throw new Error(failure);
  throw new Error(fallback);
}

export function ProposalAssistant({ active, callId, guest, draft, draftLocked, readDraft, turns, chat, onChange, onReply, undoDraft, onInsert }: {
  active: boolean;
  callId: number;
  guest: boolean;
  draft: string;
  draftLocked: boolean;
  readDraft: () => string;
  turns: ChatTurn[];
  chat: ProposalChat;
  onChange: (update: (current: ProposalChat) => ProposalChat) => void;
  onReply: (reply: ChatReply) => void;
  undoDraft?: () => void;
  onInsert: (suggestion: string) => boolean;
}) {
  const [webSearch, setWebSearch] = useState(false);
  const { message, attachments } = chat;
  const [error, setError] = useState('');
  const [working, setWorking] = useState<{ kind: 'reply' | 'upload'; label: string } | null>(null);
  const [live, setLive] = useState('');
  const request = useRef<AbortController | null>(null);
  const fileInput = useRef<HTMLInputElement>(null);
  const attachmentsMenu = useRef<HTMLDetailsElement>(null);
  const transcript = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLTextAreaElement>(null);
  const draftSuggestions = useMemo(() => turns.map(turn => draftText(parseDraft(turn.draftText ?? turn.answer)).trim()), [turns]);
  useEffect(() => () => request.current?.abort(), []);

  useEffect(() => {
    if (active && transcript.current) transcript.current.scrollTop = transcript.current.scrollHeight;
  }, [active, turns, working, error, live]);

  useEffect(() => {
    if (!active || !input.current) return;
    input.current.style.height = 'auto';
    input.current.style.height = `${input.current.scrollHeight}px`;
  }, [active, message]);

  async function run(pending: NonNullable<typeof working>, work: (signal: AbortSignal) => Promise<void>) {
    if (request.current || draftLocked) return;
    const controller = new AbortController();
    request.current = controller;
    setWorking(pending);
    setError('');
    try {
      await work(controller.signal);
    } catch (problem) {
      if (!controller.signal.aborted) {
        setError(problem instanceof Error ? problem.message : 'Något gick fel. Försök igen.');
      }
    } finally {
      if (request.current === controller) {
        request.current = null;
        if (!controller.signal.aborted) setWorking(null);
      }
    }
  }

  function stop() {
    request.current?.abort();
    request.current = null;
    setWorking(null);
    setLive('');
  }

  async function send(text: string) {
    const question = text.trim();
    if (!question) return;
    const searchThisTurn = !guest && webSearch;
    setWebSearch(false);
    // Clear the input right away: the question is already echoed above the
    // "Arbetar med förslaget…" status, so the composer should stay empty.
    onChange(current => ({ ...current, message: '' }));
    // The draft always travels with the message: the assistant edits the
    // document, it does not guess at it from an optional excerpt.
    setLive('');
    await run({ kind: 'reply', label: question }, async signal => {
      const currentDraft = readDraft();
      const excerpted = currentDraft.length > draftContextLimit;
      const response = await fetch(`/api/${guest ? 'guest/drafts' : 'proposal-drafts'}/${callId}/assistant`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          instruction: question,
          draft: currentDraft.trim() ? draftExcerpt(currentDraft) : undefined,
          attachments: attachments.length ? attachments : undefined,
          webSearch: searchThisTurn || undefined,
        }),
        signal,
      });
      const result = await readAssistantReply(response, 'AI-assistenten kunde inte svara.',
        chunk => { if (!signal.aborted) setLive(current => current + chunk); });
      if (!signal.aborted) {
        setLive('');
        result.guard = { callId, excerpted, draftAtSend: currentDraft };
        onReply(result);
      }
    });
  }

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!working && !draftLocked) void send(message);
  }

  async function attach(file: File) {
    if (attachments.length >= 3) return;
    if (file.size === 0 || file.size > 50 * 1024 * 1024) {
      setError('Välj en fil på högst 50 MB som innehåller text.');
      return;
    }
    await run({ kind: 'upload', label: file.name }, async signal => {
      const form = new FormData();
      form.append('file', file);
      const response = await fetch(`/api/${guest ? 'guest/drafts' : 'proposal-drafts'}/${callId}/assistant/attachments`, {
        method: 'POST', body: form, signal,
      });
      const result = await readResult<AttachmentSource>(response, 'Bilagan kunde inte läsas.');
      if (!signal.aborted) onChange(current => ({ ...current, attachments: [...current.attachments, result] }));
    });
  }

  function chooseFile() {
    if (attachmentsMenu.current) attachmentsMenu.current.open = false;
    fileInput.current?.click();
  }

  function addToDraft(text: string, index: number) {
    const plain = draftSuggestions[index];
    const added = !!plain && draft.includes(plain);
    return <button type="button" className="proposal-action"
      disabled={!plain || added || draftLocked}
      onClick={() => {
        setError(onInsert(text) ? '' : 'Texten kunde inte läggas till. Försök igen.');
      }}>{added ? 'Tillagt i utkastet' : 'Lägg i utkastet'}</button>;
  }

  return (
    <section className="proposal-thread" hidden={!active} aria-label="Samtal med AI-assistenten">
      <div className="proposal-transcript" ref={transcript} role="log" tabIndex={0} aria-label="Konversation">
        <div className="proposal-transcript-inner">
          {turns.length === 0 && working?.kind !== 'reply' && (
            <div className="proposal-welcome">
              <h3>Vad vill du arbeta med?</h3>
              <div className="proposal-starters">
                <button type="button" className="proposal-action" disabled={!!working || draftLocked}
                  onClick={() => void send('Gå igenom utlysningen. Vilka krav behöver vi uppfylla och vad gör vi först?')}>
                  Gå igenom kraven
                </button>
                <button type="button" className="proposal-action" disabled={!!working || draftLocked}
                  onClick={() => void send(guest ? goNoGoPrompt.replace('för 3DI', 'för min organisation')
                    .replace('företagsmaterial som styrker påståenden', 'mina underlag som styrker påståenden') : goNoGoPrompt)}>
                  Go/no-go: söbarhet och krav
                </button>
                <button type="button" className="proposal-action" disabled={!!working || draftLocked || attachments.length >= 3}
                  onClick={chooseFile}>Bifoga en fil</button>
              </div>
            </div>
          )}
          {turns.map((turn, index) => (
            <article className="proposal-turn" key={index}>
              <p className="proposal-question" aria-label="Du">{turn.question}</p>
              <div className="proposal-answer">
                <h3>AI-assistent</h3>
                <ProposalText text={turn.answer} actions={!turn.draftText && addToDraft(turn.answer, index)} />
                {turn.webSearched && <p className="proposal-source-details">{turn.webSearchNote ?? 'Sökte på webben'}</p>}
                {turn.draftText && <section className="proposal-artifact">
                  <h4>Utkastet har uppdaterats av assistenten</h4>
                  <ProposalText text={turn.draftText} />
                  {turn.rewriteApplied === false && <p className="proposal-guard-note">Skrivningen tillades inte automatiskt (utdrag, avbruten generering eller ändrat utkast). Kopiera den om du vill använda den.</p>}
                  {index === turns.length - 1 && undoDraft && <div className="proposal-text-actions">
                    <button type="button" className="proposal-action" disabled={draftLocked}
                      onClick={undoDraft}>Ångra AI-skrivningen</button>
                  </div>}
                </section>}
                {turn.truncated && <div className="proposal-text-actions">
                  <span>Svaret nådde AI:ns längdgräns.</span>
                  {index === turns.length - 1 && <button type="button" className="proposal-action"
                    disabled={!!working || draftLocked}
                    onClick={() => void send('Fortsätt där det senaste svaret avbröts. Upprepa inte den färdiga texten.')}>
                    Fortsätt
                  </button>}
                </div>}
                {!!turn.sources?.length && <details className="proposal-source-details">
                  <summary>{turn.sources.some(source => source.error) ? 'Källor · vissa kunde inte läsas' : 'Lästa källor'}</summary>
                  <ul>{turn.sources.map(source => <li key={source.url}>
                    <a href={source.url} target="_blank" rel="noreferrer">{source.url}</a>
                    {source.error && <div>{source.error}</div>}
                  </li>)}</ul>
                </details>}
                {!guest && !!turn.company?.length && <details className="proposal-source-details">
                  <summary>Företagsmaterial i svaret</summary>
                  <ul>{turn.company.map(item => <li key={item.title}>
                    {item.url
                      ? <a href={item.url} target="_blank" rel="noreferrer">{item.title}</a>
                      : <span>{item.title}</span>}
                    <div>{item.kind === 'proposal' ? 'Tidigare ansökan' :
                      item.kind === 'project' ? 'Projektbeskrivning' : 'Företagsprofil'}</div>
                  </li>)}</ul>
                </details>}
              </div>
            </article>
          ))}
          {working?.kind === 'reply' && <>
            <p className="proposal-question" aria-label="Du">{working.label}</p>
            {live
              ? <div className="proposal-answer">
                <h3>AI-assistent</h3>
                <ProposalText text={live} />
              </div>
              : <p className="proposal-working" role="status">Arbetar med förslaget…</p>}
          </>}
        </div>
      </div>
      <div className="proposal-composer-wrap">
        {error && <p className="proposal-compose-status" role="alert">{error}</p>}
        {working?.kind === 'upload' && <p className="proposal-compose-status" role="status">Läser {working.label}…</p>}
        <form className="proposal-composer" onSubmit={submit}>
          {(attachments.length > 0) && <ul className="proposal-attachments" aria-label="Bifogat underlag">
            {attachments.map((attachment, index) => (
              <li key={index}>
                <span title={attachment.truncated ? 'Första 12 000 tecknen' : attachment.name}>
                  {attachment.name}{attachment.truncated && ' (utdrag)'}
                </span>
                <button type="button" disabled={!!working} aria-label={`Ta bort ${attachment.name}`}
                  onClick={() => onChange(current => ({
                    ...current, attachments: current.attachments.filter((_, position) => position !== index),
                  }))}>×</button>
              </li>
            ))}
          </ul>}
          <textarea ref={input} rows={1} maxLength={4000} value={message} readOnly={!!working || draftLocked}
            aria-label="Meddelande till AI-assistenten"
            placeholder={working ? 'Arbetar med förslaget…' : turns.length ? 'Fortsätt samtalet…' : 'Skriv till AI-assistenten…'}
            onChange={event => {
              const value = event.target.value;
              onChange(current => ({ ...current, message: value }));
            }}
            onKeyDown={event => {
              if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) {
                event.preventDefault();
                if (!working && !draftLocked && message.trim()) event.currentTarget.form?.requestSubmit();
              }
            }} />
          <div className="proposal-composer-bar">
            <input ref={fileInput} type="file" hidden multiple accept=".pdf,.docx,.dotx,.xlsx,.txt"
              onChange={event => {
                const files = Array.from(event.target.files ?? []);
                event.target.value = '';
                for (const file of files.slice(0, Math.max(0, 3 - attachments.length))) void attach(file);
              }} />
            <details className="proposal-attachment-menu" ref={attachmentsMenu}>
              <summary aria-label="Lägg till underlag" title="Lägg till underlag">+</summary>
              <div>
                <button type="button" className="proposal-action" disabled={!!working || draftLocked || attachments.length >= 3}
                  onClick={chooseFile}>Bifoga fil <small>PDF, DOCX, DOTX, XLSX eller TXT · upp till 3 filer, 50 MB per fil</small></button>
              </div>
            </details>
            {!guest && <label className="proposal-web-search">
              <input type="checkbox" checked={webSearch} disabled={!!working || draftLocked}
                aria-describedby={webSearch ? 'proposal-web-search-notice' : undefined}
                onChange={event => setWebSearch(event.target.checked)} />
              Sök på webben
            </label>}
            {working ? <button type="button" className="proposal-send" onClick={stop} aria-label="Avbryt" title="Avbryt">■</button>
              : <button type="submit" className="proposal-send" disabled={!message.trim() || draftLocked}
                aria-label="Skicka" title="Skicka">↑</button>}
          </div>
          {!guest && webSearch && <small id="proposal-web-search-notice">
            En kort version av frågan och utlysningens titel skickas till externa sökmotorer. Undvik känsliga uppgifter.
          </small>}
        </form>
      </div>
    </section>
  );
}
