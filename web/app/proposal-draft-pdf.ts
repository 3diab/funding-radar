// Renders the proposal draft to a PDF in the browser.
// The draft is rich HTML, so the page is drawn to a canvas with html2canvas,
// split into A4 pages, and assembled into a real PDF with pdf-lib.
// (The pdfjs-dist dependency stays unused for now; remove it if this path wins.)
import html2canvas from 'html2canvas';
import { PDFDocument } from 'pdf-lib';

const A4_WIDTH_PX = 794;   // 210 mm at 96 dpi
const A4_HEIGHT_PX = 1123; // 297 mm at 96 dpi
const MARGIN_PX = 48;     // ~13 mm page margin

export async function draftHtmlToPdf(title: string, subtitle: string, html: string): Promise<Blob> {
  // Render off-screen at full width so tables and long lines keep their shape.
  // Absolute (not fixed) positioning: fixed elements are viewport-sized and clip long drafts.
  const frame = document.createElement('div');
  frame.style.cssText = `position:absolute;left:-10000px;top:0;width:${A4_WIDTH_PX - MARGIN_PX * 2}px;` +
    'background:#fff;color:#111;font:16px/1.6 "Segoe UI",Arial,sans-serif;padding:0;';
  frame.innerHTML =
    `<h1 style="font-size:22px;margin:0 0 4px;">ÖVNINGSUTKAST – EJ FÖR INSÄNDNING</h1>` +
    `<h2 style="font-size:19px;margin:0 0 4px;">${escapeHtml(title)}</h2>` +
    `<p style="font-style:italic;margin:0 0 18px;">${escapeHtml(subtitle)}</p>` +
    `<div class="pdf-body">${html}</div>`;
  document.body.appendChild(frame);

  try {
    const canvas = await html2canvas(frame, {
      backgroundColor: '#ffffff',
      scale: 2,
      windowWidth: A4_WIDTH_PX,
      windowHeight: Math.max(1, frame.scrollHeight),
      useCORS: true,
    });

    // Slice the tall canvas into A4-proportioned pages.
    const pageHeightPx = Math.floor((canvas.width * A4_HEIGHT_PX) / A4_WIDTH_PX);
    const pages = Math.max(1, Math.ceil(canvas.height / pageHeightPx));

    const pdf = await PDFDocument.create();
    pdf.setTitle(`Övningsutkast – ${title}`);
    pdf.setProducer('FundingRadar');

    for (let page = 0; page < pages; page++) {
      const slice = document.createElement('canvas');
      slice.width = canvas.width;
      slice.height = Math.min(pageHeightPx, canvas.height - page * pageHeightPx);
      const context = slice.getContext('2d');
      if (!context) continue;
      context.fillStyle = '#ffffff';
      context.fillRect(0, 0, slice.width, slice.height);
      context.drawImage(canvas, 0, -page * pageHeightPx);

      const pdfPage = pdf.addPage([A4_WIDTH_PX * 0.75, A4_HEIGHT_PX * 0.75]); // 72 dpi points
      const image = await pdf.embedJpg(await slice.toDataURL('image/jpeg', 0.92));
      pdfPage.drawImage(image, {
        x: 0,
        y: 0,
        width: pdfPage.getWidth(),
        height: pdfPage.getHeight(),
      });
    }

    const bytes = await pdf.save();
    return new Blob([new Uint8Array(bytes)], { type: 'application/pdf' });
  } finally {
    frame.remove();
  }
}

function escapeHtml(text: string) {
  return text
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;');
}