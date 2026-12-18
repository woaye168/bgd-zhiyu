import { diffLines } from 'diff'
import { Editor } from '@tiptap/vue-3'
import StarterKit from '@tiptap/starter-kit'
import { Markdown } from '@tiptap/markdown'
import { closeHistory } from '@tiptap/pm/history'
import { TextSelection } from '@tiptap/pm/state'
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

// Single line breaks in imported Markdown are text inside one paragraph.
function splitSelectedLines(tr) {
  const {from,to,anchor,head}=tr.selection
  const breaks=[]
  // Include the two adjacent soft breaks so unselected lines stay outside the list.
  tr.doc.nodesBetween(Math.max(0,from-1),Math.min(tr.doc.content.size,to+1),(node,pos)=>{
    if (!node.isText) return node.type.name==='paragraph'
    for (const match of node.text.matchAll(/\n/g)) {
      const at=pos+match.index
      if (at>=from-1 && at<=to) breaks.push(at)
    }
  })
  for (const at of breaks.reverse()) {
    tr.delete(at,at+1).split(at)
    // The right boundary splits first. Keep the selection on its left side.
    if (at===to) tr.setSelection(TextSelection.create(tr.doc,anchor,head))
  }
}

// Blank lines and different bullets can split one selection across several lists.
// Lift only the selected items, not their unselected neighbours or subtasks.
function liftTasks(tr) {
  const items=[]
  tr.doc.nodesBetween(tr.selection.from,tr.selection.to,(node,pos)=>{
    if (node.type.name!=='taskItem') return
    items.push([pos+1,pos+node.nodeSize-1])
    return false
  })
  for (const [start,end] of items.reverse()) {
    tr.lift(tr.doc.resolve(start).blockRange(tr.doc.resolve(end)),0)
  }
}

export function taskBlocked({doc,selection}) {
  let blocked=false
  doc.nodesBetween(selection.from,selection.to,node=>{
    if (['table','codeBlock','rawBlock'].includes(node.type.name)) blocked=true
    return !blocked && !node.isTextblock
  })
  return blocked
}

function toggleTasks({tr,chain,editor}) {
  if (!editor.isEditable || taskBlocked(tr)) return false
  closeHistory(tr)
  const {paragraph,taskList,taskItem}=tr.doc.type.schema.nodes
  const {$from,$to,empty}=tr.selection
  const range=$from.blockRange($to)
  const toggle=()=>chain().toggleList('taskList','taskItem').run()
  if (range?.depth!==0 || empty) return toggle()
  const blocks=tr.doc.children.slice(range.startIndex,range.endIndex)
  if (blocks.length===1 || !blocks.some(node=>node.type===taskList)) {
    splitSelectedLines(tr)
    return toggle()
  }
  if (blocks.every(node=>node.type===taskList)) {
    liftTasks(tr)
    return true
  }
  // Wrapping the whole selection would strip checked states from existing tasks.
  if (blocks.some(node=>node.type!==taskList && node.type!==paragraph)) return false
  splitSelectedLines(tr)
  const positions=[]
  tr.doc.nodesBetween(tr.selection.from,tr.selection.to,(_node,pos)=>{ positions.push(pos); return false })
  for (let i=positions.length-1;i>=0;i--) {
    const pos=positions[i]
    if (tr.doc.nodeAt(pos).type===paragraph) {
      tr.wrap(tr.doc.resolve(pos+1).blockRange(),[{type:taskList},{type:taskItem}])
    }
    if (i<positions.length-1) tr.join(pos+tr.doc.nodeAt(pos).nodeSize)
  }
  return true
}

const EditorTaskList=TaskList.extend({
  addCommands() { return {toggleTaskList:()=>toggleTasks} }
})

export function visualDocument(text, editable, update) {
  const editor = new Editor({
    extensions: [StarterKit.configure({
      link: { openOnClick: false, autolink: false, linkOnPaste:false, isAllowedUri: safeAddress },
      trailingNode: false, underline: false
    }), TableKit.configure({table:{resizable:false}}), EditorTaskList,
    TaskItem.configure({nested:true,a11y:{checkboxLabel:node=>'待办 '+node.textContent.slice(0,60)}}),
    ...hybridNodes, Markdown],
    content: '', editable,
    editorProps: {
      attributes: { spellcheck:'false', 'aria-label':'可视化正文' },
      handleKeyDown(view,event) {
        if (event.key==='Enter' && !event.isComposing && editor.isActive('taskItem')) view.dispatch(closeHistory(view.state.tr))
        return false
      },
      handleDOMEvents: {
        click(view,event) {
          // The task node view toggles on change, after click. Keep even rapid clicks separately undoable.
          if (view.editable && event.target.matches('input[type=checkbox]')) view.dispatch(closeHistory(view.state.tr))
          return false
        },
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
