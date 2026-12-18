import { isListItem } from './hybrid.js'

// Use the native WebView2 text input transaction so Ctrl+Z restores source edits.
function replace(input,start,end,value,offset=value.length,length=0) {
  input.focus()
  input.setSelectionRange(start,end)
  if (!document.execCommand('insertText',false,value)) {
    input.setRangeText(value,start,end,'end')
    input.dispatchEvent(new Event('input',{bubbles:true}))
  }
  input.setSelectionRange(start+offset,start+offset+length)
}

const task=/^([ \t]*)([-*+][ \t]+)\[[ xX]\](?:[ \t]+|$)/
const list=/^[ \t]*(?:[-*+]|\d+[.)])[ \t]+/

function followsList(text,start) {
  return start>0 && list.test(text.slice(text.lastIndexOf('\n',start-2)+1,start-1))
}

export function taskEnter(event) {
  const input=event.target
  const {selectionStart:pos,selectionEnd,value:text}=input
  if (event.isComposing || input.readOnly || pos!==selectionEnd) return
  const start=text.slice(0,pos).lastIndexOf('\n')+1
  const end=text.indexOf('\n',pos)
  const line=text.slice(start,end<0?text.length:end)
  const match=line.match(task)
  if (!match || pos<start+match[0].trimEnd().length || !isListItem(text,start)) return
  event.preventDefault()
  if (line.length===match[0].length) replace(input,start,start+line.length,followsList(text,start)?'\n':'')
  else replace(input,pos,pos,`\n${match[1]}${match[2]}[ ] `)
}

function toggleTasks(input,from,to,lines) {
  const remove=lines.every(line=>!line.trim() || task.test(line)) && lines.some(line=>task.test(line))
  const result=lines.map(line=>{
    if (remove) return line.replace(task,'$1')
    if (task.test(line) || (lines.length>1 && !line.trim())) return line
    return line.replace(/^([ \t]*)(?:(?:[-*+]|\d+[.)])[ \t]+)?/,'$1- [ ] ')
  }).join('\n')
  // A single newline lets Markdown treat plain text as part of the last list item.
  const text=input.value, following=text.slice(to+1).split('\n',1)[0]
  const before=remove && followsList(text,from) && lines[0].trim()?'\n':''
  const separate=remove ? task.test(following) : following.trim() && !list.test(following)
  const after=separate && result && !/\n[ \t]*$/.test(result)?'\n':''
  // Keep separators out of the selection and the entire edit in one undo step.
  const selected=input.selectionStart!==input.selectionEnd
  const caret=selected?0:Math.max(0,input.selectionStart-to+result.length)
  replace(input,from,to,before+result+after,before.length+caret,selected?result.length:0)
}

const wrap = {bold:'**',italic:'*',strike:'~~',code:'`',codeBlock:'```\n'}
export function formatSource(input, mark, value) {
  if (!input || input.readOnly) return
  const {selectionStart:start,selectionEnd:end,value:text}=input
  const selection=text.slice(start,end)
  if (mark==='undo' || mark==='redo') {
    input.focus()
    document.execCommand(mark)
    return
  }
  if (mark==='link') {
    const label=value.label.replace(/([\[\]])/g,'\\$1')
    replace(input,start,end,`[${label}](${value.href})`)
    return
  }
  if (mark==='table') {
    const prefix=start && text[start-1]!=='\n'?'\n\n':''
    const table=prefix+'| 标题 1 | 标题 2 | 标题 3 |\n| --- | --- | --- |\n|  |  |  |\n|  |  |  |\n'
    replace(input,start,start,table,prefix.length+2,4)
    return
  }
  if (wrap[mark]) {
    let left=wrap[mark], right=mark==='codeBlock'?'\n```':left
    if (mark==='codeBlock') {
      if (start && text[start-1]!=='\n') left='\n'+left
      if (end<text.length && text[end]!=='\n') right+='\n'
    }
    const body=selection || (mark.startsWith('code')?'代码':'文字')
    replace(input,start,end,left+body+right,left.length,body.length)
    return
  }
  const from=text.slice(0,start).lastIndexOf('\n')+1
  const next=text.indexOf('\n',end)
  const to=selection.endsWith('\n')?end-1:next<0?text.length:next
  const lines=text.slice(from,to).split('\n')
  if (mark==='taskList') return toggleTasks(input,from,to,lines)
  const result=lines.map((line,index)=>{
    if (mark==='heading') return (value?'#'.repeat(value)+' ':'')+line.replace(/^#{1,6} /,'')
    const prefix=mark==='bulletList'?'- ':mark==='orderedList'?`${index+1}. `:'> '
    return prefix+line
  }).join('\n')
  replace(input,from,to,result)
}
