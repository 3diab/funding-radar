import { getSchema, getText, getTextSerializersFromSchema } from '@tiptap/core';
import { TableKit } from '@tiptap/extension-table';
import { TaskItem, TaskList } from '@tiptap/extension-list';
import { DOMParser as DraftParser, type Node } from '@tiptap/pm/model';
import StarterKit from '@tiptap/starter-kit';
import rehypeStringify from 'rehype-stringify';
import remarkBreaks from 'remark-breaks';
import remarkGfm from 'remark-gfm';
import remarkParse from 'remark-parse';
import remarkRehype from 'remark-rehype';
import { unified } from 'unified';

// Keep the existing Content field readable by both draft formats.
const richDraftPrefix = '<!--fundingradar-draft-html:v1-->';
export const draftContentLimit = 2_000_000;

export const proposalDraftExtensions = [
  StarterKit.configure({ link: { openOnClick: false } }),
  TableKit,
  TaskList,
  TaskItem.configure({ nested: true }),
];

const schema = getSchema(proposalDraftExtensions);
const textSerializers = getTextSerializersFromSchema(schema);
const markdown = unified().use(remarkParse).use(remarkGfm).use(remarkBreaks)
  .use(remarkRehype).use(rehypeStringify);

export function parseDraft(content: string): Node {
  const template = document.createElement('template');
  if (content.startsWith(richDraftPrefix)) {
    template.innerHTML = content.slice(richDraftPrefix.length);
  } else {
    template.innerHTML = String(markdown.processSync(content));
    template.content.querySelectorAll<HTMLElement>('ul.contains-task-list').forEach(list => {
      list.dataset.type = 'taskList';
      list.querySelectorAll<HTMLElement>(':scope > li.task-list-item').forEach(item => {
        const check = item.querySelector<HTMLInputElement>(':scope > input, :scope > p > input');
        item.dataset.type = 'taskItem';
        item.dataset.checked = String(check?.hasAttribute('checked') ?? false);
        check?.remove();
      });
    });
  }
  return DraftParser.fromSchema(schema).parse(template.content);
}

export function draftText(node: Node) {
  return getText(node, { blockSeparator: '\n', textSerializers });
}

export function storeDraftHtml(html: string) {
  return richDraftPrefix + html;
}
