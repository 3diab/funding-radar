export async function downloadProposal(kind: 'pdf' | 'docx', title: string, subtitle: string, id: number, html: string) {
  const file = kind === 'pdf'
    ? await (await import('./proposal-draft-pdf')).draftHtmlToPdf(title, subtitle, html)
    : await (await import('./proposal-draft-docx')).draftHtmlToDocx(title, subtitle, html);
  const url = URL.createObjectURL(file);
  const link = document.createElement('a');
  link.href = url;
  link.download = `ovningsutkast-${id}.${kind}`;
  link.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
