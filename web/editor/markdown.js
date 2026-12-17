import { diffArrays, diffLines } from 'diff'
import { Editor } from '@tiptap/vue-3'
import StarterKit from '@tiptap/starter-kit'
import { Markdown } from '@tiptap/markdown'
import { TableKit } from '@tiptap/extension-table'

export const lf = text => text.replace(/\r\n?/g, '\n')
export const ending = text => text.match(/\r\n|\r|\n/)?.[0] || '\n'

// Unknown extensions must never be fed into a lossy visual conversion.
export function sourceReason(text) {
  if (text.length > 500_000) return '较大的文档已使用源码模式'
  if (/^---[ \t]*\n|^\+\+\+[ \t]*\n|^\s*:::|^\s*(```|~~~)\s*mermaid\b|^\s*\[[^\]]+\]:|^\s*[-+*] \[[ xX]\]/im.test(text)) return '包含特殊 Markdown 语法，已使用源码模式保护原文'
  if (/<[!/?a-zA-Z]|!\[|\$\$|\$[^\n$]+\$|\\\(|\\\[|\[\[|\{\{/.test(text)) return '包含图片、公式或扩展标记，已使用源码模式保护原文'
  return ''
}

export function safeAddress(value) {
  const url = value.trim()
  return url && !/[\s<>"\\\x00-\x1f]/.test(url) && !url.startsWith('//') &&
    (!/^[a-z][\w+.-]*:/i.test(url) || /^(https?:\/\/|mailto:)/i.test(url))
}

const clean = text => text.replace(/^\n+|\n+$/g, '')
// TableKit wraps each GFM table with one extra line break on each side.
const fromVisual = text => clean(text)
  .replace(/\n\n\n(?=\|[^\n]*\|\n\|[ :|-]+\|)/g,'\n\n')
  .replace(/(\|[^\n]*\|)\n\n\n(?=\S)/g,'$1\n\n')
function comparable(line) {
  if (/^\s*\|.*\|\s*$/.test(line)) {
    return line.trim().split('|').map(cell => cell.trim().replace(/^(:?)-+(:?)$/, '$1---$2')).join('|')
  }
  return line.replace(/^(\s*)[*+-] /, '$1- ')
}

// Match normalized lines to their original spelling. A missing line (null) marks
// a separator inserted by Tiptap after an ATX heading. Reject other differences.
function originalLines(text, canonical) {
  const original=clean(text).split('\n')
  let cursor=0
  const pairs=[]
  for (const [i,line] of canonical.entries()) {
    if (cursor<original.length && comparable(original[cursor])===comparable(line)) pairs.push(original[cursor++])
    else if (!line && /^#{1,6} /.test(canonical[i-1]) && cursor<original.length) pairs.push(null)
    else return null
  }
  return cursor===original.length ? pairs : null
}

export function visualDocument(text, editable, update) {
  const editor = new Editor({
    extensions: [StarterKit.configure({
      link: { openOnClick: false, autolink: false, linkOnPaste:false, isAllowedUri: safeAddress },
      trailingNode: false, underline: false
    }), TableKit.configure({table:{resizable:false}}), Markdown],
    contentType: 'markdown', content: text, editable,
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
  const normalized = fromVisual(editor.getMarkdown())
  const canonical = normalized.split('\n'), original = originalLines(text, canonical)
  if (!original) {
    editor.destroy()
    return null
  }
  const prefix = text.match(/^\n*/)[0], suffix = text.slice(prefix.length).match(/\n*$/)[0]
  const restoreLines = original.some((line,i)=>line !== canonical[i])
  const baseline = editor.getJSON()
  editor.on('update', () => {
    let revised = fromVisual(editor.getMarkdown())
    if (revised === normalized && JSON.stringify(editor.getJSON()) === JSON.stringify(baseline)) { update(text); return }
    if (restoreLines) {
      const parts = diffArrays(canonical, revised.split('\n'), {timeout:40})
      if (parts) {
        let pos = 0
        const lines = []
        for (const part of parts) {
          if (part.added) lines.push(...part.value)
          else {
            if (!part.removed) {
              for (let i=pos;i<pos+part.count;i++) {
                if (original[i]!==null) lines.push(original[i])
                else if (!/^#{1,6} /.test(lines.at(-1))) lines.push('')
              }
            }
            pos += part.count
          }
        }
        revised = lines.join('\n')
      }
    }
    update(prefix + revised + suffix)
  })
  return editor
}

export function compareLines(disk, draft) {
  const parts = diffLines(disk,draft,{timeout:150,ignoreNewlineAtEof:false})
  if (!parts) return null
  return parts.map(p=>({kind:p.added?'added':p.removed?'removed':'same',value:p.value}))
}
