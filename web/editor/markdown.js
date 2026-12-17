import { diffLines } from 'diff'
import { Editor } from '@tiptap/vue-3'
import StarterKit from '@tiptap/starter-kit'
import { Markdown } from '@tiptap/markdown'
import { TableKit } from '@tiptap/extension-table'
import TaskList from '@tiptap/extension-task-list'
import TaskItem from '@tiptap/extension-task-item'
import { hybridNodes } from './nodes.js'
import { attachHybrid } from './hybrid.js'

export const lf = text => text.replace(/\r\n?/g, '\n')
export const ending = text => text.match(/\r\n|\r|\n/)?.[0] || '\n'

export function sourceReason(text) {
  if (text.length > 500_000) return '较大的文档已使用源码模式'
  if (text.includes('\0')) return '包含无法安全显示的字符，已保留源码'
  return ''
}

export function safeAddress(value) {
  const url = value.trim()
  return url && !/[\s<>"\\\x00-\x1f]/.test(url) && !url.startsWith('//') &&
    (!/^[a-z][\w+.-]*:/i.test(url) || /^(https?:\/\/|mailto:)/i.test(url))
}

export function visualDocument(text, editable, update) {
  const editor = new Editor({
    extensions: [StarterKit.configure({
      link: { openOnClick: false, autolink: false, linkOnPaste:false, isAllowedUri: safeAddress },
      trailingNode: false, underline: false
    }), TableKit.configure({table:{resizable:false}}), TaskList,
    TaskItem.configure({nested:true,a11y:{checkboxLabel:node=>'待办 '+node.textContent.slice(0,60)}}),
    ...hybridNodes, Markdown],
    content: '', editable,
    editorProps: {
      attributes: { spellcheck:'false', 'aria-label':'可视化正文' },
      handleDOMEvents: {
        paste(view,event) {
          event.preventDefault()
          const text = event.clipboardData?.getData('text/plain')
          if (text && view.editable) view.pasteText(text)
          return true
        }
      },
      handleDrop: () => true,
      handleClick(_view,_pos,e) { if (e.target.closest('a')) {e.preventDefault(); return true} return false }
    }
  })
  try { attachHybrid(editor,text,update) }
  catch (error) { editor.destroy(); throw error }
  return editor
}

export function compareLines(disk, draft) {
  const parts = diffLines(disk,draft,{timeout:150,ignoreNewlineAtEof:false})
  if (!parts) return null
  return parts.map(p=>({kind:p.added?'added':p.removed?'removed':'same',value:p.value}))
}
