// Converts the proposal draft's rich HTML to a .docx Blob in the browser.
// The draft editor stores content as HTML, so the export walks that HTML
// structure and maps it onto Word paragraphs, runs, lists and tables.
import {
  AlignmentType,
  Document,
  HeadingLevel,
  LevelFormat,
  Packer,
  Paragraph,
  Table,
  TableCell,
  TableRow,
  TextRun,
  UnderlineType,
  WidthType,
} from 'docx';

const MAX_TEXT_LENGTH = 2_000_000;

interface RunStyle {
  bold?: boolean;
  italics?: boolean;
  underline?: { type: (typeof UnderlineType)[keyof typeof UnderlineType] };
}

function runsFromHtml(html: string, base: RunStyle = {}): TextRun[] {
  const template = document.createElement('template');
  template.innerHTML = html;
  const runs: TextRun[] = [];

  function walk(node: Node, style: RunStyle) {
    if (node.nodeType === Node.TEXT_NODE) {
      const text = node.textContent ?? '';
      if (text) runs.push(new TextRun({ text, ...style }));
      return;
    }
    // Document fragments are transparent containers: walk into them unchanged.
    if (node.nodeType === Node.DOCUMENT_FRAGMENT_NODE) {
      node.childNodes.forEach(child => walk(child, style));
      return;
    }
    if (node.nodeType !== Node.ELEMENT_NODE) return;
    const element = node as HTMLElement;
    const tag = element.tagName.toLowerCase();
    const next: RunStyle = {
      bold: style.bold || tag === 'strong' || tag === 'b',
      italics: style.italics || tag === 'em' || tag === 'i',
      underline: style.underline || (tag === 'u' ? { type: UnderlineType.SINGLE } : undefined),
    };
    if (tag === 'br') {
      runs.push(new TextRun({ text: '', break: 1, ...base }));
      return;
    }
    element.childNodes.forEach(child => walk(child, next));
  }

  walk(template.content, base);
  return runs.length ? runs : [new TextRun({ text: '', ...base })];
}

function paragraphFromHtml(html: string, options: { heading?: (typeof HeadingLevel)[keyof typeof HeadingLevel]; bullet?: boolean; numbered?: boolean } = {}) {
  const { heading, bullet, numbered } = options;
  return new Paragraph({
    ...(heading !== undefined ? { heading } : {}),
    ...(bullet ? { bullet: { level: 0 } } : {}),
    ...(numbered ? { numbering: { reference: 'draft-numbered-list', level: 0 } } : {}),
    children: runsFromHtml(html),
  });
}

const HEADING_TAGS: Record<string, (typeof HeadingLevel)[keyof typeof HeadingLevel]> = {
  h1: HeadingLevel.HEADING_1,
  h2: HeadingLevel.HEADING_2,
  h3: HeadingLevel.HEADING_3,
  h4: HeadingLevel.HEADING_4,
  h5: HeadingLevel.HEADING_5,
  h6: HeadingLevel.HEADING_6,
};

function blockToParagraphs(block: HTMLElement): Paragraph[] {
  const tag = block.tagName.toLowerCase();
  if (tag in HEADING_TAGS) return [paragraphFromHtml(block.innerHTML, { heading: HEADING_TAGS[tag] })];
  if (tag === 'ul' || tag === 'ol') {
    const items = Array.from(block.children).filter(child => child.tagName.toLowerCase() === 'li');
    return items.map(item => paragraphFromHtml(item.innerHTML, { bullet: tag === 'ul', numbered: tag === 'ol' }));
  }
  if (tag === 'blockquote') {
    return Array.from(block.children).length
      ? Array.from(block.children).flatMap(child => blockToParagraphs(child as HTMLElement))
      : [new Paragraph({ style: 'Quote', children: runsFromHtml(block.innerHTML) })];
  }
  if (tag === 'pre') {
    return [new Paragraph({ children: runsFromHtml(block.textContent ?? '') })];
  }
  return [paragraphFromHtml(block.innerHTML)];
}

function tableToRows(table: HTMLElement): TableRow[] {
  const rows = Array.from(table.querySelectorAll('tr'));
  return rows.map(row => new TableRow({
    children: Array.from(row.children).map(cell => new TableCell({
      children: [new Paragraph({
        children: runsFromHtml((cell as HTMLElement).innerHTML),
      })],
    })),
  }));
}

export async function draftHtmlToDocx(title: string, subtitle: string, html: string): Promise<Blob> {
  const template = document.createElement('template');
  template.innerHTML = html;
  const children: (Paragraph | Table)[] = [
    new Paragraph({ text: 'ÖVNINGSUTKAST – EJ FÖR INSÄNDNING', heading: HeadingLevel.HEADING_1 }),
    new Paragraph({ text: title, heading: HeadingLevel.HEADING_2 }),
    new Paragraph({ children: [new TextRun({ text: subtitle, italics: true })] }),
    new Paragraph({ text: '' }),
  ];

  let remaining = MAX_TEXT_LENGTH;
  const walk = (node: Node) => {
    if (remaining <= 0) return;
    node.childNodes.forEach(child => {
      if (remaining <= 0) return;
      if (child.nodeType === Node.ELEMENT_NODE) {
        const element = child as HTMLElement;
        const tag = element.tagName.toLowerCase();
        if (tag === 'table') {
          children.push(new Table({ rows: tableToRows(element), width: { size: 100, type: WidthType.PERCENTAGE } }));
          remaining -= (element.textContent?.length ?? 0);
          return;
        }
        if (/^(h[1-6]|ul|ol|blockquote|pre|p|div)$/.test(tag)) {
          blockToParagraphs(element).forEach(paragraph => children.push(paragraph));
          remaining -= (element.textContent?.length ?? 0);
          return;
        }
      }
      walk(child);
    });
  };
  walk(template.content);

  const wordDocument = new Document({
    numbering: {
      config: [{
        reference: 'draft-numbered-list',
        levels: [{ level: 0, format: LevelFormat.DECIMAL, text: '%1.', alignment: AlignmentType.START, start: 1 }],
      }],
    },
    sections: [{ children }],
    styles: {
      default: {
        document: {
          run: { font: 'Calibri', size: 22 },
        },
      },
      paragraphStyles: [{
        id: 'Quote',
        name: 'Quote',
        basedOn: 'Normal',
        paragraph: { indent: { left: 720 } },
        run: { italics: true },
      }],
    },
  });
  return Packer.toBlob(wordDocument);
}