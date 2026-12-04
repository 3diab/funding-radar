'use client';

import { FormEvent, useEffect, useState } from 'react';

export function Keywords({ onChanged }: { onChanged: () => void }) {
  const [keywords, setKeywords] = useState<string[] | null>(null);
  const [keyword, setKeyword] = useState('');
  const [pending, setPending] = useState(false);
  const [message, setMessage] = useState('');

  async function refresh() {
    const response = await fetch('/api/keywords');
    setKeywords(await response.json());
  }

  useEffect(() => {
    refresh();
  }, []);

  async function add(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setPending(true);
    setMessage('');
    try {
      const response = await fetch('/api/keywords', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ keyword }),
      });
      const data = await response.json();
      if (!response.ok) throw new Error(data.message ?? 'Nyckelordet kunde inte läggas till.');
      setKeywords(data);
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
      const data = await response.json();
      if (!response.ok) throw new Error(data.message ?? 'Nyckelordet kunde inte tas bort.');
      setKeywords(data);
      setMessage('"${word}" har tagits bort.');
      onChanged();
    } catch (error) {
      setMessage(error instanceof Error ? error.message : 'Nyckelordet kunde inte tas bort.');
    } finally { setPending(false); }
  }

  return (
    <section className="settings-section" aria-labelledby="keyword-title">
      <div className="section-heading"><h2 id="keyword-title">Matchningsord</h2></div>
      <form className="notice single-field-form" onSubmit={add}>
        <label>Nytt ord eller fras<input value={keyword} onChange={event => setKeyword(event.target.value)}
          maxLength={80} required /></label>
        <button type="submit" className="refresh-button" disabled={pending}>Lägg till nyckelord</button>
      </form>
      <p className="refresh-message" role="status">{message}</p>
      {keywords && (
        <ul className="keyword-list" aria-label="Aktiva matchningsord">
          {keywords.map(word => (
            <li key={word}>
              {word}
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
