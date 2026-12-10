'use client';

import { type FormEvent, useEffect, useMemo, useRef, useState } from 'react';
import { draftText, parseDraft } from './proposal-draft-format';
import { ProposalText } from './proposal-text';

interface TemplateSource {
  name: string;
  text: string;
  truncated: boolean;
}

export interface ChatTurn {
  question: string;
  answer: string;
  draftText?: string;
}

export interface ChatReply {
  turn: ChatTurn;
  notes: string;
  createdVersion?: number;
}

export interface ProposalChat {
  message: string;
  templates: TemplateSource[];
  useDraft: boolean;
}

export const emptyProposalChat: ProposalChat = { message: '', templates: [], useDraft: false };
const draftContextLimit = 12_000;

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

export function ProposalAssistant({ active, callId, draft, draftLocked, turns, chat, onChange, onReply, onInsert }: {
  active: boolean;
  callId: number;
  draft: string;
  draftLocked: boolean;
  turns: ChatTurn[];
  chat: ProposalChat;
  onChange: (update: (current: ProposalChat) => ProposalChat) => void;
  onReply: (reply: ChatReply) => void;
  onInsert: (suggestion: string) => boolean;
}) {
  const { message, templates, useDraft } = chat;
  const [error, setError] = useState('');
  const [working, setWorking] = useState<{ kind: 'reply' | 'upload'; label: string } | null>(null);
  const request = useRef<AbortController | null>(null);
  const fileInput = useRef<HTMLInputElement>(null);
  const attachmentsMenu = useRef<HTMLDetailsElement>(null);
  const transcript = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLTextAreaElement>(null);
  const draftSuggestions = useMemo(() => turns.map(turn => draftText(parseDraft(turn.draftText ?? turn.answer)).trim()), [turns]);
  useEffect(() => () => request.current?.abort(), []);

  useEffect(() => {
    if (active && transcript.current) transcript.current.scrollTop = transcript.current.scrollHeight;
  }, [active, turns, working, error]);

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
  }

  async function send(text: string) {
    const question = text.trim();
    if (!question) return;
    onChange(current => ({ ...current, message: question }));
    await run({ kind: 'reply', label: question }, async signal => {
      const response = await fetch(`/api/proposal-drafts/${callId}/assistant`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          instruction: question,
          draft: useDraft && draft.trim() ? draftExcerpt(draft) : undefined,
          templates: templates.length ? templates : undefined,
        }),
        signal,
      });
      const result = await readResult<ChatReply>(response, 'AI-assistenten kunde inte svara.');
      if (!signal.aborted) {
        onReply(result);
        onChange(current => ({ ...current, message: '', useDraft: false }));
      }
    });
  }

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!working && !draftLocked) void send(message);
  }

  async function attach(file: File) {
    if (templates.length >= 3) return;
    if (file.size === 0 || file.size > 10 * 1024 * 1024) {
      setError('Välj en fil på högst 10 MB som innehåller text.');
      return;
    }
    await run({ kind: 'upload', label: file.name }, async signal => {
      const form = new FormData();
      form.append('file', file);
      const response = await fetch(`/api/proposal-drafts/${callId}/assistant/templates`, {
        method: 'POST', body: form, signal,
      });
      const result = await readResult<TemplateSource>(response, 'Mallen kunde inte läsas.');
      if (!signal.aborted) onChange(current => ({ ...current, templates: [...current.templates, result] }));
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
                <button type="button" className="proposal-action" disabled={!!working || draftLocked || templates.length >= 3}
                  onClick={chooseFile}>Bifoga en mall</button>
              </div>
            </div>
          )}
          {turns.map((turn, index) => (
            <article className="proposal-turn" key={index}>
              <p className="proposal-question" aria-label="Du">{turn.question}</p>
              <div className="proposal-answer">
                <h3>AI-assistent</h3>
                <ProposalText text={turn.answer} actions={!turn.draftText && addToDraft(turn.answer, index)} />
                {turn.draftText && <section className="proposal-artifact">
                  <h4>Förslag till utkast</h4>
                  <ProposalText text={turn.draftText} actions={addToDraft(turn.draftText, index)} />
                </section>}
              </div>
            </article>
          ))}
          {working?.kind === 'reply' && <>
            <p className="proposal-question" aria-label="Du">{working.label}</p>
            <p className="proposal-working" role="status">Arbetar med förslaget…</p>
          </>}
        </div>
      </div>
      <div className="proposal-composer-wrap">
        {error && <p className="proposal-compose-status" role="alert">{error}</p>}
        {working?.kind === 'upload' && <p className="proposal-compose-status" role="status">Läser {working.label}…</p>}
        <form className="proposal-composer" onSubmit={submit}>
          {(templates.length > 0 || useDraft) && <ul className="proposal-attachments" aria-label="Bifogat underlag">
            {templates.map((template, index) => (
              <li key={index}>
                <span title={template.truncated ? 'Första 12 000 tecknen' : template.name}>
                  {template.name}{template.truncated && ' (utdrag)'}
                </span>
                <button type="button" disabled={!!working} aria-label={`Ta bort ${template.name}`}
                  onClick={() => onChange(current => ({
                    ...current, templates: current.templates.filter((_, position) => position !== index),
                  }))}>×</button>
              </li>
            ))}
            {useDraft && <li><span>{draft.length > draftContextLimit ? 'Utdrag ur utkastet' : 'Utkastet'}</span>
              <button type="button" disabled={!!working} aria-label="Ta bort utkastet från meddelandet"
                onClick={() => onChange(current => ({ ...current, useDraft: false }))}>×</button>
            </li>}
          </ul>}
          <textarea ref={input} rows={1} maxLength={4000} value={message} readOnly={!!working || draftLocked}
            aria-label="Meddelande till AI-assistenten"
            placeholder={turns.length ? 'Fortsätt samtalet…' : 'Skriv till AI-assistenten…'}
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
            <input ref={fileInput} type="file" hidden accept=".pdf,.docx,.dotx,.xlsx,.txt"
              onChange={event => {
                const file = event.target.files?.[0];
                event.target.value = '';
                if (file) void attach(file);
              }} />
            <details className="proposal-attachment-menu" ref={attachmentsMenu}>
              <summary aria-label="Lägg till underlag" title="Lägg till underlag">+</summary>
              <div>
                <button type="button" className="proposal-action" disabled={!!working || draftLocked || templates.length >= 3}
                  onClick={chooseFile}>Bifoga mall <small>PDF, Word, Excel eller TXT</small></button>
                {draft.trim() && <button type="button" className="proposal-action" disabled={!!working || useDraft}
                  onClick={() => {
                    if (attachmentsMenu.current) attachmentsMenu.current.open = false;
                    onChange(current => ({ ...current, useDraft: true }));
                    input.current?.focus();
                  }}>Ta med utkastet i nästa meddelande</button>}
              </div>
            </details>
            {working ? <button type="button" className="proposal-send" onClick={stop} aria-label="Avbryt" title="Avbryt">■</button>
              : <button type="submit" className="proposal-send" disabled={!message.trim() || draftLocked}
                aria-label="Skicka" title="Skicka">↑</button>}
          </div>
        </form>
      </div>
    </section>
  );
}
