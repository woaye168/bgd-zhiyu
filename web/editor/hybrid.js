import MarkdownIt from 'markdown-it'
import { diffArrays } from 'diff'
import { isHistoryTransaction } from '@tiptap/pm/history'

// Markdown-it only supplies boundaries. No HTML renderer is used for user content.
const parser = new MarkdownIt({html:true,linkify:false})
parser.block.ruler.before('table','zhiyu-block',(state,line,end,silent)=>{
  if (state.level || state.sCount[line] > 3) return false
  const row=i=>state.src.slice(state.bMarks[i],state.eMarks[i]).trim()
  const first=row(line)
  let kind, close
  if (line===0 && /^(---|\+\+\+)$/.test(first)) {
    kind='yaml'
    close=s=>s===first || first==='---' && s==='...'
  } else if (first.startsWith('$$') || first.startsWith('\\[')) {
    kind='math'
    const delimiter=first.startsWith('$$')?'$$':'\\]'
    if (first.length===2 || !first.endsWith(delimiter)) close=s=>s.endsWith(delimiter)
  } else if (/^:{3,}\s*\S/.test(first)) {
    kind='raw'
    let depth=1
    close=s=>{
      if (/^:{3,}\s*\S/.test(s)) depth++
      if (/^:{3,}$/.test(s)) depth--
      return depth===0
    }
  } else if (/^!\[[^\]]*\]\((?:[^()]|\([^()]*\))*\)$/.test(first)) kind='image'
  else if (/^\[.+?\]:\s+|^<<<\s|^\[\[toc\]\]$/i.test(first)) kind='raw'
  else return false
  let after=line+1
  if (close) {
    while (after<end && !close(row(after))) after++
    if (after===end) {
      if (kind==='yaml') return false
      after=line+1
    } else after++
  }
  if (silent) return true
  const token=state.push('protected','',0)
  token.map=[line,after]
  token.info=kind
  state.line=after
  return true
},{alt:['paragraph','reference']})

// A marker in a fenced code sample or a protected block is not an editable task.
export function isListItem(text,start) {
  const line=text.slice(0,start).split('\n').length-1
  const tokens=[]
  parser.block.parse(text,parser,{},tokens)
  return tokens.some(token=>token.type==='list_item_open' && token.map[0]===line)
}

// Cache offsets, not parser tokens, while the caret moves through the same source.
export function protectedTaskRanges(text) {
  const tokens=[], offsets=[0]
  parser.block.parse(text,parser,{},tokens)
  for (let i=text.indexOf('\n');i>=0;i=text.indexOf('\n',i+1)) offsets.push(i+1)
  return tokens.filter(t=>['table_open','fence','code_block','protected','html_block'].includes(t.type))
    .map(({map:[from,to]})=>[offsets[from],offsets[to]??text.length+1])
}

function blocks(text) {
  const lines=text.split('\n'), offsets=[]
  let cursor=0
  for (const line of lines) {offsets.push(cursor); cursor+=line.length+1}
  const result=[]
  function add(first,after,kind) {
    while (after>first && !lines[after-1].trim()) after--
    if (first===after) return
    const start=offsets[first], end=offsets[after-1]+lines[after-1].length
    result.push({raw:text.slice(start,end),start,end,kind})
  }
  const tokens=parser.parse(text,{})
  for (const [index,token] of tokens.entries()) {
    if (!token.map || token.level!==0 || token.nesting<0) continue
    let [first,after]=token.map
    // Marked separates adjacent checkbox and bullet items. Preserve maps for
    // these groups so that checking a task leaves ordinary list items intact.
    if (token.type==='bullet_list_open') {
      let task
      for(let i=index+1; i<tokens.length && tokens[i].level>0; i++) {
        const item=tokens[i]
        if (item.level!==1 || item.type!=='list_item_open') continue
        const line=item.map[0]
        const next=/^\s*[-*+]\s+\[[ Xx]\]/.test(lines[line])
        if (line>first && (next!==task || (next && !lines[line-1].trim()))) {
          add(first,line,'')
          first=line
        }
        task=next
      }
    }
    const kind=token.type==='protected'? token.info : token.type==='html_block'? 'html' :
      token.type==='fence'? (/^mermaid\b/i.test(token.info.trim())?'mermaid':'code') :
      token.type==='code'?'raw':''
    add(first,after,kind)
  }
  return result
}

const rawNode=(raw,kind,inline=false)=>({type:inline?'rawInline':'rawBlock',attrs:{raw,kind}})
const inlineSpecial=/(`+)([^\n]*?)\1|!\[[^\n\]]*\](?:\((?:[^()\n]|\([^()\n]*\))*\)|\[[^\n\]]*\])|\$\$[^\n]*?\$\$|\$[^$\n]+\$|\\\([^\n]*?\\\)|\\\[[^\n]*?\\\]|<!--[\s\S]*?-->|<([a-z][\w:-]*)\b[^<>]*?>[^<>]*?<\/\3\s*>|<[!?/a-z][^>\n]*>|\[\[[^\n]*?\]\]|\{\{[^\n]*?\}\}|\[[^\n\]]+\]\[[^\n\]]*\]/gi

// Temporarily mask extension syntax, then put the original bytes back in atoms.
// Never give marked HTML, images, or uncertain raw tags to parse as active content.
function parseInlineAware(manager,raw) {
  const atoms=[]
  if (raw.includes('\ue000') || raw.includes('\ue001')) return null
  const masked=raw.replace(inlineSpecial,part=>{
    if (part.startsWith('`')) return part
    const kind=part.startsWith('!')?'image':part.startsWith('<')?'html':/^[\\$]/.test(part)?'math':'raw'
    const id=atoms.push(rawNode(part,kind,true))-1
    return `\ue000${id}\ue001`
  })
  if (/<[!/?a-zA-Z]|!\[|^\s*(?:```|~~~|:::)/m.test(masked)) return null
  let restored=0
  function restore(node) {
    if (node.content) node.content=node.content.flatMap(restore)
    if (!node.text?.includes('\ue000')) return [node]
    const children=[]
    for (const part of node.text.split(/(\ue000\d+\ue001)/)) {
      if (!part) continue
      if (part.startsWith('\ue000')) {
        children.push({...atoms[Number(part.slice(1,-1))],marks:node.marks})
        restored++
      } else children.push({...node,text:part})
    }
    return children
  }
  // The task tokenizer expects a space after the marker, even on an empty item.
  const doc=manager.parse(masked.replace(/^([ \t]*[-*+][ \t]+\[[ xX]\])$/gm,'$1 '))
  if (atoms.length) restore(doc)
  if (restored!==atoms.length || doc.content?.length!==1) return null
  return doc.content[0]
}

const checkbox=/^([ \t]*[-*+][ \t]+\[)([ xX])(\])/gm
function comparable(text) {
  return text.split('\n').map(line=>{
    if (line.includes('|')) return line.trim().replace(/^\||\|$/g,'').split('|')
      .map(cell=>cell.trim().replace(/^(:?)-+(:?)$/,'$1---$2')).join('|')
    return line.trimEnd().replace(/^(\s*)[*+-]\s+/, '$1- ')
      .replace(/^(\s*- \[)([Xx ])\]\s*/,(_,start,value)=>start+value.toLowerCase()+'] ')
  }).join('\n')
}

function serialize(manager,node) {
  if (node.type.name==='rawBlock') return node.attrs.raw
  return manager.serialize({type:'doc',content:[node.toJSON()]}).replace(/^\n+|\n+$/g,'')
}

function importBlock(editor,block) {
  const {raw,kind}=block
  if (kind==='code') {
    const fenced=raw.match(/^```([\w.+#-]*)\n([\s\S]*?)\n```$/)
    if (fenced && !/^\s*```/m.test(fenced[2])) {
      const node=editor.schema.nodes.codeBlock.create({language:fenced[1]||null},fenced[2]?editor.schema.text(fenced[2]):null)
      return {node,canonical:serialize(editor.markdown,node)}
    }
    return {node:editor.schema.nodeFromJSON(rawNode(raw,'raw')),canonical:raw}
  }
  if (!kind) {
    try {
      const json=parseInlineAware(editor.markdown,raw)
      if (json) {
        const node=editor.schema.nodeFromJSON(json)
        node.check()
        const canonical=serialize(editor.markdown,node)
        if (comparable(raw)===comparable(canonical)) return {node,canonical}
      }
    } catch { /* An unsupported block remains locally editable as source. */ }
  }
  return {node:editor.schema.nodeFromJSON(rawNode(raw,kind||'raw')),canonical:raw}
}

function restoreSpelling(block,canonical) {
  if (canonical===block.canonical) return block.raw
  if (block.canonical===block.raw) return canonical
  // TaskItem always normalizes bullets, spacing and X to x. A checkmark-only
  // change must touch exactly the marker, including on nested task lists.
  if (block.node.type.name==='taskList' &&
      canonical.replace(checkbox,'$1 $3')===block.canonical.replace(checkbox,'$1 $3')) {
    const checks=[...canonical.matchAll(checkbox)]
    let index=0
    return block.raw.replace(checkbox,(match,prefix,old,end)=>{
      const checked=checks[index++]?.[2]
      return !checked || old.toLowerCase()===checked.toLowerCase()?match:prefix+checked+end
    })
  }
  if (!block.canonical.includes('\n') && block.node.type.name!=='taskList') return canonical
  const before=block.canonical.split('\n'), after=canonical.split('\n')
  // Tiptap pads every cell when a single wider value is entered. Keep the
  // layout of all unaffected rows, including the separator and header.
  if (block.node.type.name==='table' && before.length===after.length) {
    const original=block.raw.split('\n')
    return after.map((line,i)=>comparable(line)===comparable(before[i])?original[i]:line).join('\n')
  }
  const changes=diffArrays(before,after,{timeout:25})
  if (!changes) return canonical
  const original=block.raw.split('\n'), result=[]
  let pos=0
  for (const change of changes) {
    if (change.added) result.push(...change.value)
    else {
      if (!change.removed) result.push(...original.slice(pos,pos+change.count))
      pos+=change.count
    }
  }
  return result.join('\n')
}

export function attachHybrid(editor,text,update) {
  const originals=blocks(text)
  if (!originals.length) originals.push({raw:'',start:text.length,end:text.length,kind:''})
  const ids=new WeakMap(), cache=new WeakMap()
  const content=originals.map((block,i)=>{
    const value=block.raw ? importBlock(editor,block) : {node:editor.schema.nodes.paragraph.create(),canonical:''}
    Object.assign(block,value,{index:i})
    ids.set(block.node,block)
    // Lifting a middle item splits the wrapper but retains the untouched task items.
    if (block.node.type.name==='taskList') block.node.forEach(item=>ids.set(item,block))
    return block.node
  })
  const state=editor.state
  editor.view.dispatch(state.tr.replaceWith(0,state.doc.content.size,content).setMeta('addToHistory',false))
  let ranges=[]
  const prefix=text.slice(0,originals[0].start), suffix=text.slice(originals.at(-1).end)
  function rebuild(doc) {
    const next=[]
    let out=prefix, previous=null
    doc.forEach((node,from,i)=>{
      const origin=ids.get(node) || (node.type.name==='taskList' && ids.get(node.firstChild))
      if (i) {
        let gap=previous && origin?.index===previous.index+1 ? text.slice(previous.end,origin.start) : '\n\n'
        // Different bullet styles can start separate list blocks without a blank line.
        // Once one becomes a paragraph it needs a real paragraph boundary.
        if (gap==='\n' && previous?.node.type.name==='taskList' && origin?.node.type.name==='taskList' &&
            (node.type.name==='paragraph' || doc.child(i-1).type.name==='paragraph')) gap='\n\n'
        out+=gap
      }
      const start=out.length
      if (origin && origin.node.eq(node)) out+=origin.raw
      else {
        let raw=cache.get(node)
        if (raw===undefined) {
          raw=serialize(editor.markdown,node)
          if(origin) raw=restoreSpelling(origin,raw)
          cache.set(node,raw)
        }
        out+=raw
      }
      next.push({from,to:from+node.nodeSize,start,end:out.length})
      previous=origin
    })
    ranges=next
    return out+suffix
  }
  if (rebuild(editor.state.doc)!==text) throw Error('无法安全还原 Markdown')
  editor.zhiyuRanges=()=>ranges
  editor.on('update',({transaction})=>{
    const doc=editor.state.doc
    // Undoing a list lift may recreate its wrapper instead of reusing the original node.
    if (isHistoryTransaction(transaction) && doc.childCount===originals.length) {
      doc.forEach((node,_pos,i)=>{
        if (!ids.has(node) && node.eq(originals[i].node)) ids.set(node,originals[i])
      })
    }
    // Map each edited top-level block back to its immutable original, even when
    // preceding blocks changed length. New nodes get their own default spacing.
    transaction.before.forEach((node,oldStart)=>{
      const origin=ids.get(node)
      if (!origin) return
      const from=transaction.mapping.map(oldStart,1)
      if (from>=doc.content.size) return
      const changed=doc.nodeAt(from)
      if (changed && !ids.has(changed) && doc.resolve(from).depth===0) ids.set(changed,origin)
    })
    update(rebuild(doc))
  })
}
