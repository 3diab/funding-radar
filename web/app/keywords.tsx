'use client';

import { FormEvent, useEffect, useState } from 'react';

interface KeywordGroup {
  category: string;
  keywords: string[];
}

// Mirrors the server-side group order; "Auto" lets the server classify a new word.
const groupNames = ['Spel', 'AI/ML', 'Kärnteknik', 'XR', 'Finansiering & program', 'Övrigt'];

export function Keywords({ onChanged }: { onChanged: () => void }) {
  const [groups, setGroups] = useState<KeywordGroup[] | null>(null);
  const [active, setActive] = useState('');
  const [keyword, setKeyword] = useState('');
  const [group, setGroup] = useState('');
  const [pending, setPending] = useState(false);
  const [message, setMessage] = useState('');

  // Keep the open tab valid after adds and removes move words between groups.
  function keepActive(data: KeywordGroup[]) {
    setActive(current => data.some(item => item.category === current)
      ? current
      : data.find(item => item.keywords.length > 0)?.category ?? '');
  }

  async function refresh() {
    const response = await fetch('/api/keywords');
    const data = await response.json() as KeywordGroup[];
    setGroups(data);
    keepActive(data);
  }

  useEffect(() => {
    refresh();
  }, []);

  async function add(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setPending(true);
    setMessage('');
    const added = keyword.trim();
    try {
      const response = await fetch('/api/keywords', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ keyword, category: group }),
      });
      const raw = await response.json() as KeywordGroup[] | { message?: string };
      if (!response.ok) throw new Error(Array.isArray(raw) ? 'Nyckelordet kunde inte läggas till.' : raw.message ?? 'Nyckelordet kunde inte läggas till.');
      const data = raw as KeywordGroup[];
      setGroups(data);
      keepActive(data);
      // Jump to the tab where the new word landed so it is visible at once.
      const home = data.find(item => item.keywords.includes(added));
      if (home) setActive(home.category);
      setKeyword('');
      setMessage('Nyckelordet har lagts till. Matchningen är uppdaterad.');
      onChanged();
    } catch (error) {
      setMessage(error instanceof Error ? error.message : 'Nyckelordet kunde inte läggas till.');
    } finally { setPending(false); }
  }

  async function remove(word: string) {
    setPending(true);
    setMessage('');
    try {
      const response = await fetch(`/api/keywords?keyword=${encodeURIComponent(word)}`, { method: 'DELETE' });
      const raw = await response.json() as KeywordGroup[] | { message?: string };
      if (!response.ok) throw new Error(Array.isArray(raw) ? 'Nyckelordet kunde inte tas bort.' : raw.message ?? 'Nyckelordet kunde inte tas bort.');
      const data = raw as KeywordGroup[];
      setGroups(data);
      keepActive(data);
      setMessage(`"${word}" har tagits bort.`);
      onChanged();
    } catch (error) {
      setMessage(error instanceof Error ? error.message : 'Nyckelordet kunde inte tas bort.');
    } finally { setPending(false); }
  }

  async function move(word: string, category: string) {
    setPending(true);
    setMessage('');
    try {
      const response = await fetch('/api/keywords', {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ keyword: word, category }),
      });
      const raw = await response.json() as KeywordGroup[] | { message?: string };
      if (!response.ok) throw new Error(Array.isArray(raw) ? 'Nyckelordet kunde inte flyttas.' : raw.message ?? 'Nyckelordet kunde inte flyttas.');
      const data = raw as KeywordGroup[];
      setGroups(data);
      keepActive(data);
      setMessage(`"${word}" har flyttats till ${category}.`);
      onChanged();
    } catch (error) {
      setMessage(error instanceof Error ? error.message : 'Nyckelordet kunde inte flyttas.');
    } finally { setPending(false); }
  }

  return (
    <section className="settings-section" aria-labelledby="keyword-title">
      <div className="section-heading"><h2 id="keyword-title">Matchningsord</h2></div>
      <form className="notice single-field-form" onSubmit={add}>
        <label>Nytt ord eller fras<input value={keyword} onChange={event => setKeyword(event.target.value)}
          maxLength={80} required /></label>
        <label>Grupp
          <select value={group} onChange={event => setGroup(event.target.value)}>
            <option value="">Auto</option>
            {groupNames.map(name => <option key={name} value={name}>{name}</option>)}
          </select>
        </label>
        <button type="submit" className="refresh-button" disabled={pending}>Lägg till nyckelord</button>
      </form>
      <p className="refresh-message" role="status">{message}</p>
      {groups && (
        <div className="keyword-tabs" role="tablist" aria-label="Grupper av matchningsord">
          {groups.map(item => (
            <button key={item.category} type="button" role="tab" aria-selected={active === item.category}
              className="keyword-tab" onClick={() => setActive(item.category)}>
              {item.category}<span className="keyword-tab-count">{item.keywords.length}</span>
            </button>
          ))}
        </div>
      )}
      {groups && (
        <ul className="keyword-list" aria-label={`Matchningsord i ${active}`}>
          {groups.find(item => item.category === active)?.keywords.map(word => (
            <li key={word}>
              {word}
              <select
                className="keyword-move-select"
                value={active}
                disabled={pending}
                onChange={event => move(word, event.target.value)}
                title="Flytta till annan grupp"
                aria-label={`Flytta ${word} till annan grupp`}
              >
                {groupNames.map(name => <option key={name} value={name}>{name}</option>)}
              </select>
              <button
                type="button"
                className="remove-keyword-btn"
                onClick={() => remove(word)}
                title="Ta bort nyckelord"
                aria-label={`Ta bort ${word}`}
              >×</button>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}