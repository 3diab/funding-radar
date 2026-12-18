'use client';

import { forwardRef, useCallback, useEffect, useImperativeHandle, useRef, useState } from 'react';
import { getHTMLFromFragment, isNodeEmpty } from '@tiptap/core';
import type { Node } from '@tiptap/pm/model';
import { EditorContent, useEditor, useEditorState } from '@tiptap/react';
import { draftText, parseDraft, proposalDraftExtensions, storeDraftHtml } from './proposal-draft-format';
import { copyProposalContent } from './proposal-text';

export interface ProposalDraftEditorHandle {
  append: (markdown: string) => boolean;
  setContent: (markdown: string) => boolean;
  getText: () => string;
  getHtml: () => string;
  flush: () => void;
}

interface PendingDraft {
  doc: Node;
  publish: (content: string, text: string) => void;
  idleTimer: number;
  maxTimer: number;
}

export const ProposalDraftEditor = forwardRef<ProposalDraftEditorHandle, {
  initialContent: string;
  locked: boolean;
  onReady: (text: string) => void;
  onPending: () => void;
  onChange: (content: string, text: string) => void;
}>(function ProposalDraftEditor({ initialContent, locked, onReady, onPending, onChange }, ref) {
  const [copyStatus, setCopyStatus] = useState<'copied' | 'error'>();
  const [documentContent] = useState(() => typeof document === 'undefined' ? undefined : parseDraft(initialContent).toJSON());
  const pending = useRef<PendingDraft | null>(null);
  const flush = useCallback(() => {
    const snapshot = pending.current;
    if (!snapshot) return;
    pending.current = null;
    window.clearTimeout(snapshot.idleTimer);
    window.clearTimeout(snapshot.maxTimer);
    const { doc } = snapshot;
    const content = isNodeEmpty(doc) ? '' : storeDraftHtml(getHTMLFromFragment(doc.content, doc.type.schema));
    snapshot.publish(content, draftText(doc));
  }, []);

  const editor = useEditor({
    immediatelyRender: false,
    shouldRerenderOnTransaction: false,
    extensions: proposalDraftExtensions,
    content: documentContent,
    editable: !locked,
    editorProps: {
      attributes: {
        class: 'proposal-prose proposal-editor-page',
        role: 'textbox',
        'aria-multiline': 'true',
        'aria-label': 'Redigera övningsutkast',
        lang: 'sv',
        spellcheck: 'true',
      },
    },
    onCreate: ({ editor }) => onReady(draftText(editor.state.doc)),
    onUpdate: ({ editor }) => {
      if (pending.current) {
        window.clearTimeout(pending.current.idleTimer);
        pending.current.doc = editor.state.doc;
        pending.current.idleTimer = window.setTimeout(flush, 700);
      } else {
        pending.current = {
          doc: editor.state.doc,
          publish: onChange,
          idleTimer: window.setTimeout(flush, 700),
          maxTimer: window.setTimeout(flush, 4_000),
        };
        onPending();
        setCopyStatus(undefined);
      }
    },
  });

  useEffect(() => () => flush(), [flush]);

  useEffect(() => {
    editor?.setEditable(!locked, false);
  }, [editor, locked]);

  useImperativeHandle(ref, () => ({
    append(markdown) {
      if (!editor?.isEditable) return false;
      const blocks = parseDraft(markdown).toJSON().content;
      if (editor.isEmpty) return editor.commands.setContent(blocks);
      return editor.commands.insertContentAt(editor.state.doc.content.size, blocks, { updateSelection: false });
    },
    setContent(markdown) {
      if (!editor?.isEditable) return false;
      return editor.commands.setContent(parseDraft(markdown).toJSON());
    },
    getText: () => editor ? draftText(editor.state.doc) : '',
    getHtml: () => editor ? getHTMLFromFragment(editor.state.doc.content, editor.state.schema) : '',
    flush,
  }), [editor, flush]);

  const selection = useEditorState({
    editor,
    selector: ({ editor }) => ({
      heading: editor?.getAttributes('heading').level ?? 0,
      bold: editor?.isActive('bold'),
      italic: editor?.isActive('italic'),
      underline: editor?.isActive('underline'),
      bullets: editor?.isActive('bulletList'),
      numbered: editor?.isActive('orderedList'),
      undo: editor?.can().undo(),
      redo: editor?.can().redo(),
      hasContent: editor ? !editor.isEmpty : false,
    }),
  });

  async function copyDraft() {
    if (!editor) return;
    try {
      await copyProposalContent(editor.getHTML(), draftText(editor.state.doc));
      setCopyStatus('copied');
    } catch {
      setCopyStatus('error');
    }
  }

  return (
    <div className="proposal-rich-editor">
      <div className="proposal-format-bar" role="group" aria-label="Formatera utkast">
        <select aria-label="Textformat" value={selection?.heading ?? 0} disabled={locked || !editor}
          onChange={event => {
            const level = Number(event.target.value) as 0 | 1 | 2 | 3 | 4 | 5 | 6;
            if (level) editor?.chain().focus().setHeading({ level }).run();
            else editor?.chain().focus().setParagraph().run();
          }}>
          <option value={0}>Brödtext</option>
          {[1, 2, 3, 4, 5, 6].map(level => <option key={level} value={level}>Rubrik {level}</option>)}
        </select>
        <div className="proposal-format-group">
          <button type="button" className="proposal-action" aria-label="Fetstil" title="Fetstil"
            aria-pressed={!!selection?.bold} disabled={locked || !editor}
            onMouseDown={event => event.preventDefault()} onClick={() => editor?.chain().focus().toggleBold().run()}><strong>B</strong></button>
          <button type="button" className="proposal-action" aria-label="Kursiv" title="Kursiv"
            aria-pressed={!!selection?.italic} disabled={locked || !editor}
            onMouseDown={event => event.preventDefault()} onClick={() => editor?.chain().focus().toggleItalic().run()}><em>I</em></button>
          <button type="button" className="proposal-action" aria-label="Understruken" title="Understruken"
            aria-pressed={!!selection?.underline} disabled={locked || !editor}
            onMouseDown={event => event.preventDefault()} onClick={() => editor?.chain().focus().toggleUnderline().run()}><u>U</u></button>
        </div>
        <div className="proposal-format-group">
          <button type="button" className="proposal-action" aria-pressed={!!selection?.bullets} disabled={locked || !editor}
            onMouseDown={event => event.preventDefault()} onClick={() => editor?.chain().focus().toggleBulletList().run()}>Punktlista</button>
          <button type="button" className="proposal-action" aria-pressed={!!selection?.numbered} disabled={locked || !editor}
            onMouseDown={event => event.preventDefault()} onClick={() => editor?.chain().focus().toggleOrderedList().run()}>Numrerad lista</button>
        </div>
        <div className="proposal-format-group">
          <button type="button" className="proposal-action" aria-label="Ångra" title="Ångra" disabled={locked || !selection?.undo}
            onMouseDown={event => event.preventDefault()} onClick={() => editor?.chain().focus().undo().run()}>↶</button>
          <button type="button" className="proposal-action" aria-label="Gör om" title="Gör om" disabled={locked || !selection?.redo}
            onMouseDown={event => event.preventDefault()} onClick={() => editor?.chain().focus().redo().run()}>↷</button>
        </div>
        <button type="button" className="proposal-action proposal-copy-draft" disabled={!selection?.hasContent}
          onClick={() => void copyDraft()}>{copyStatus === 'copied' ? 'Kopierat' : 'Kopiera utkast'}</button>
      </div>
      {copyStatus === 'error' && <p className="proposal-draft-status" role="status">Markera texten för att kopiera den.</p>}
      <EditorContent editor={editor} />
    </div>
  );
});
