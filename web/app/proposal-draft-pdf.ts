// Renders the proposal draft to a PDF in the browser.
// The draft is rich HTML, so the page is drawn to a canvas with html2canvas,
// split into A4 pages, and assembled into a real PDF with pdf-lib.
// (The pdfjs-dist dependency stays unused for now; remove it if this path wins.)
import html2canvas from 'html2canvas';
import { PDFDocument, StandardFonts, rgb } from 'pdf-lib';

const A4_WIDTH_PX = 794;   // 210 mm at 96 dpi
const A4_HEIGHT_PX = 1123; // 297 mm at 96 dpi
const MARGIN_PX = 56;     // ~15 mm page margin

// Brand tokens from the app design.
const FJORD = '#1f4e5a';
const SIGNAL_ORANGE = '#f7931e';
const TABLE_BORDER = '#cbd9d7';
const STEN = '#5e5b55';

// Scoped styles for the exported page: brand headings, readable body, bordered
// tables and an orange accent under the title — matching the app's design.
const EXPORT_CSS = `
  .pdf-body { color: #1e222a; font-size: 15px; line-height: 1.65; }
  .pdf-body p { margin: .75rem 0; white-space: pre-line; }
  .pdf-body h1, .pdf-body h2, .pdf-body h3, .pdf-body h4, .pdf-body h5, .pdf-body h6 {
    color: ${FJORD}; font-weight: 700; line-height: 1.3;
    margin: 1.6rem 0 .6rem; page-break-after: avoid;
  }
  .pdf-body h1 { font-size: 1.45rem; padding-bottom: .3rem; border-bottom: 2px solid ${TABLE_BORDER}; }
  .pdf-body h2 { font-size: 1.22rem; }
  .pdf-body h3, .pdf-body h4, .pdf-body h5, .pdf-body h6 { font-size: 1.05rem; }
  .pdf-body :is(ul, ol) { padding-inline-start: 1.5rem; margin: .6rem 0; }
  .pdf-body li + li { margin-top: .25rem; }
  .pdf-body blockquote {
    margin: .8rem 0; padding: .1rem 0 .1rem .9rem;
    border-left: 4px solid ${SIGNAL_ORANGE}; color: ${STEN}; font-style: italic;
  }
  .pdf-body pre {
    font-family: Consolas, monospace; font-size: .85em;
    background: #f4f6f5; border: 1px solid ${TABLE_BORDER}; border-radius: 6px;
    padding: .6rem .8rem; overflow-wrap: anywhere;
  }
  .pdf-body table { border-collapse: collapse; width: 100%; margin: .8rem 0; }
  .pdf-body :is(th, td) { border: 1px solid ${TABLE_BORDER}; padding: .375rem .625rem; text-align: left; overflow-wrap: normal; }
  .pdf-body th { background: #f1f0eb; font-weight: 600; }
  .pdf-body a { color: ${FJORD}; text-decoration: none; }
  .pdf-body hr { border: none; border-top: 1px solid ${TABLE_BORDER}; margin: 1.4rem 0; }
`;

export async function draftHtmlToPdf(title: string, subtitle: string, html: string): Promise<Blob> {
  // Render off-screen at full width so tables and long lines keep their shape.
  // Absolute (not fixed) positioning: fixed elements are viewport-sized and clip long drafts.
  const frame = document.createElement('div');
  frame.style.cssText = `position:absolute;left:-10000px;top:0;width:${A4_WIDTH_PX - MARGIN_PX * 2}px;` +
    'background:#fff;color:#1e222a;font:15px/1.65 "Segoe UI",Arial,sans-serif;padding:0;';
  frame.innerHTML =
    `<style>${EXPORT_CSS}</style>` +
    `<p style="margin:0 0 6px;font-size:12px;font-weight:700;letter-spacing:.04em;text-transform:uppercase;color:${SIGNAL_ORANGE};">Övningsutkast – ej för insändning</p>` +
    `<h1 style="font-size:26px;margin:0 0 6px;padding:0;border:none;color:${FJORD};">${escapeHtml(title)}</h1>` +
    `<p style="font-style:italic;margin:0 0 26px;padding-bottom:10px;color:${STEN};border-bottom:3px solid ${SIGNAL_ORANGE};">${escapeHtml(subtitle)}</p>` +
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

    // Slice the tall canvas into A4-proportioned pages, reserving a footer
    // band at the bottom of every page for the page number.
    const footerPx = 48; // 24 pt at scale 2
    const pageHeightPx = Math.floor((canvas.width * A4_HEIGHT_PX) / A4_WIDTH_PX);
    const usablePx = pageHeightPx - footerPx;
    const pages = Math.max(1, Math.ceil(canvas.height / usablePx));

    const pdf = await PDFDocument.create();
    pdf.setTitle(`Övningsutkast – ${title}`);
    pdf.setProducer('FundingRadar');
    const font = await pdf.embedFont(StandardFonts.Helvetica);
    const grey = rgb(0.37, 0.36, 0.33);

    for (let page = 0; page < pages; page++) {
      const slice = document.createElement('canvas');
      slice.width = canvas.width;
      slice.height = Math.min(usablePx, canvas.height - page * usablePx);
      const context = slice.getContext('2d');
      if (!context) continue;
      context.fillStyle = '#ffffff';
      context.fillRect(0, 0, slice.width, slice.height);
      context.drawImage(canvas, 0, -page * usablePx);

      const pdfPage = pdf.addPage([A4_WIDTH_PX * 0.75, A4_HEIGHT_PX * 0.75]); // 72 dpi points
      const image = await pdf.embedJpg(await slice.toDataURL('image/jpeg', 0.92));
      pdfPage.drawImage(image, {
        x: 0,
        y: 0,
        width: pdfPage.getWidth(),
        height: slice.height * (pdfPage.getHeight() / pageHeightPx),
      });

      const footer = `FundingRadar · Övningsutkast – ej för insändning · sida ${page + 1} / ${pages}`;
      pdfPage.drawText(footer, {
        x: (pdfPage.getWidth() - font.widthOfTextAtSize(footer, 8)) / 2,
        y: 16,
        size: 8,
        font,
        color: grey,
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