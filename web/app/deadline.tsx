export const deadlineFormat = new Intl.DateTimeFormat('sv-SE', {
  day: 'numeric',
  month: 'short',
  year: 'numeric',
  timeZone: 'Europe/Stockholm',
});

export function Deadline({ value, withTime = false }: { value: string | null; withTime?: boolean }) {
  const date = value ? new Date(value) : null;
  if (!date || Number.isNaN(date.getTime())) return <>–</>;

  const time = withTime ? date.toLocaleTimeString('sv-SE', {
    hour: '2-digit',
    minute: '2-digit',
    timeZone: 'Europe/Stockholm',
  }) : null;

  return <time dateTime={date.toISOString()}>{deadlineFormat.format(date)}{time && ` kl. ${time}`}</time>;
}
