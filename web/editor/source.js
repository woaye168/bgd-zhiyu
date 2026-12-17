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
  const to=selection.endsWith('\n')?end-1:text.indexOf('\n',end)
  const lines=text.slice(from,to<0 ? text.length : to).split('\n')
  const result=lines.map((line,index)=>{
    if (mark==='heading') return (value?'#'.repeat(value)+' ':'')+line.replace(/^#{1,6} /,'')
    const prefix=mark==='bulletList'?'- ':mark==='orderedList'?`${index+1}. `:'> '
    return prefix+line
  }).join('\n')
  replace(input,from,to<0?text.length:to,result)
}
