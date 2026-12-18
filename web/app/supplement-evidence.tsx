export interface Supplement {
  id: number;
  text: string;
  fileName: string | null;
  sourceUrl: string | null;
  addedBy: string;
  addedAt: string;
  facts: { category: string; text: string }[];
}

const labels = {
  deadline: 'Sista ansökningsdag',
  opening: 'Öppning',
  funding: 'Finansiering och medfinansiering',
  eligibility: 'Behörighet',
  partners: 'Samverkanskrav',
  application: 'Ansökningsprocess',
};

function sourceLink(value: string | null) {
  if (!value) return null;
  try {
    const url = new URL(value);
    return ['https:', 'http:'].includes(url.protocol) && !url.username && !url.password ? url.href : null;
  } catch {
    return null;
  }
}

export function SupplementEvidence({ item }: { item: Supplement }) {
  const source = sourceLink(item.sourceUrl);
  return (
    <div>
      {item.fileName && <strong>{item.fileName}</strong>}
      <span>{item.addedBy} · {new Date(item.addedAt).toLocaleString('sv-SE', {
        dateStyle: 'medium', timeStyle: 'short', timeZone: 'Europe/Stockholm',
      })}{source && <> · <a href={source} target="_blank" rel="noopener noreferrer">Källa ↗</a></>}</span>
      {!!item.facts?.length && <dl className="supplement-facts">
        {Object.entries(labels).map(([category, label]) => {
          const matches = item.facts.filter(fact => fact.category === category);
          return matches.length > 0 && (
            <div key={category}>
              <dt>{label}</dt>
              {matches.map(fact => <dd key={fact.text}>{fact.text}</dd>)}
            </div>
          );
        })}
      </dl>}
      <details>
        <summary>Visa underlagets text</summary>
        <p>{item.text}</p>
      </details>
    </div>
  );
}
