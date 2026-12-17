import { NodeSelection, Selection, TextSelection } from '@tiptap/pm/state'
import './position.css'

const clamp = (value, max) => Math.max(0,Math.min(max,value))
const mirrors = new WeakMap()
const retained = new WeakMap()
let cancelCorrection, removeFlash

// A mirror with the textarea's exact text width lets Range use Blink's own wrapping,
// including tabs, CJK punctuation, emoji and font fallback. No guessed column counts.
function layout(source) {
  let state = mirrors.get(source)
  if (!state) {
    const mirror = document.createElement('div')
    mirror.className = 'zh-mirror'
    mirror.setAttribute('aria-hidden','true')
    document.body.append(mirror)
    state = {mirror, lines:[], range:document.createRange()}
    mirrors.set(source,state)
  }
  const {mirror,range} = state
  if (state.text !== source.value) {
    state.text = source.value
    const lines = [0]
    for (let i=0; i<state.text.length; ++i) if (state.text[i]==='\n') lines.push(i+1)
    state.lines = lines
    mirror.textContent = state.text + '\u200b'
    const width = `${Math.max(46, 22+String(lines.length).length*8)}px`
    source.style.setProperty('--zh-gutter',width)
    state.numbers?.style.setProperty('--zh-gutter',width)
  }
  const css = getComputedStyle(source)
  const width = source.clientWidth-parseFloat(css.paddingLeft)-parseFloat(css.paddingRight)
  const style = mirror.style
  for (const prop of ['font','lineHeight','letterSpacing','wordSpacing','textIndent','whiteSpace','overflowWrap','wordBreak','tabSize','direction']) {
    if (style[prop] !== css[prop]) style[prop] = css[prop]
  }
  style.width = `${width}px`
  const lineHeight = parseFloat(css.lineHeight) || parseFloat(css.fontSize)*1.2
  const pad = parseFloat(css.paddingTop)
  const top = mirror.getBoundingClientRect().top
  state.height = lineHeight
  state.y = offset => {
    const pos = clamp(offset,state.text.length)
    range.setStart(mirror.firstChild,pos)
    range.setEnd(mirror.firstChild,pos+1)
    const rect = range.getClientRects()[0]
    return rect ? rect.top-top + rect.height/2 + pad : pad+lineHeight/2
  }
  return state
}

function firstAt(count, predicate) {
  let lo = 0, hi = count
  while (lo<hi) {
    const mid = (lo+hi) >>> 1
    if (predicate(mid)) hi = mid
    else lo = mid+1
  }
  return lo
}

export function gutter(source) {
  source.classList.add('zh-source')
  const numbers = document.createElement('div')
  numbers.className = 'zh-gutter'
  numbers.setAttribute('aria-hidden','true')
  source.after(numbers)
  const model = layout(source)
  model.numbers = numbers
  let frame
  function draw() {
    if (!source.isConnected) return
    const {lines,y,height} = layout(source)
    const top = source.scrollTop, bottom = top+source.clientHeight
    const active = firstAt(lines.length,i=>lines[i]>source.selectionStart)-1
    numbers.style.setProperty('--zh-gutter',source.style.getPropertyValue('--zh-gutter'))
    numbers.style.lineHeight = `${height}px`
    const fragment = document.createDocumentFragment()
    for (let i=firstAt(lines.length,n=>y(lines[n])>=top-height);i<lines.length;++i) {
      const center = y(lines[i])
      if (center>bottom+height) break
      const line = document.createElement('span')
      line.textContent = i+1
      if (active===i) line.className = 'current'
      line.style.top = `${center-top-height/2}px`
      fragment.append(line)
    }
    numbers.replaceChildren(fragment)
  }
  function queue() { cancelAnimationFrame(frame); frame=requestAnimationFrame(draw) }
  const events = ['scroll','input','selectionchange','select','focus']
  for (const event of events) source.addEventListener(event,queue)
  const observer = new ResizeObserver(queue)
  observer.observe(source)
  model.queue = queue
  draw()
  return () => {
    observer.disconnect()
    for (const event of events) source.removeEventListener(event,queue)
    cancelAnimationFrame(frame)
    numbers.remove()
    model.mirror.remove()
    mirrors.delete(source)
    source.classList.remove('zh-source')
    source.style.removeProperty('--zh-gutter')
  }
}

// Pair editable PM text runs with their literal Markdown. Node boundaries are
// deliberately separate: e.g. the first character of a heading follows its #.
function runs(doc, block, text) {
  const node = doc.nodeAt(block.from)
  if (!node || node.isAtom) return []
  const result = []
  let cursor = block.start
  if (node.type.name==='codeBlock' && /^\s*(```|~~~)/.test(text.slice(cursor,block.end))) cursor=text.indexOf('\n',cursor)+1
  node.descendants((child,relative) => {
    const from = block.from+1+relative
    if (child.isText) {
      const start = text.indexOf(child.text,cursor)
      if (start<cursor || start+child.text.length>block.end) return
      cursor = start+child.text.length
      result.push({from,to:from+child.nodeSize,start,end:cursor})
    } else if (child.isAtom && child.attrs.raw) {
      const start = text.indexOf(child.attrs.raw,cursor)
      if (start<cursor || start+child.attrs.raw.length>block.end) return
      cursor = start+child.attrs.raw.length
      result.push({from,to:from+child.nodeSize,start,end:cursor,atom:true})
    }
  })
  return result
}

function mapOffsets(editor,text) {
  const ranges = editor.zhiyuRanges?.() || []
  const doc = editor.state.doc
  const cache = new Map()
  function blockAt(pos,visual) {
    const key = visual ? 'to' : 'end'
    return ranges[Math.min(ranges.length-1,firstAt(ranges.length,i=>visual ? ranges[i][key]>pos : ranges[i][key]>=pos))]
  }
  function convert(pos,visual,preferNext=false) {
    const block=blockAt(pos,visual)
    if (!block) return visual ? 0 : Math.min(1,doc.content.size)
    const [a,b,c,d] = visual ? ['from','to','start','end'] : ['start','end','from','to']
    if (!cache.has(block)) cache.set(block,runs(doc,block,text))
    const segments = cache.get(block)
    if (segments.length) {
      const run = segments.find(r=>preferNext ? r[b]>pos : r[b]>=pos) || segments.at(-1)
      const offset = clamp(pos-run[a],run[b]-run[a])
      return run[c]+Math.round(offset*(run[d]-run[c])/Math.max(1,run[b]-run[a]))
    }
    if (doc.nodeAt(block.from)?.isAtom) return block[c]
    const ratio = clamp((pos-block[a])/Math.max(1,block[b]-block[a]),1)
    return block[c]+Math.round(ratio*(block[d]-block[c]))
  }
  function atomAt(pos,visual) {
    const block = blockAt(pos,visual)
    if (!block) return null
    if (doc.nodeAt(block.from)?.isAtom) return block
    if (!cache.has(block)) cache.set(block,runs(doc,block,text))
    return cache.get(block).find(run=>run.atom && (visual ? run.from===pos : run.start<=pos && pos<run.end))
  }
  return {atomAt,toSource:(pos,preferNext)=>convert(pos,true,preferNext),toVisual:pos=>convert(pos,false)}
}

function pmGeometry(editor,area) {
  const view = editor.view, root = area.getBoundingClientRect()
  const y = pos => {
    const box = view.coordsAtPos(pos)
    return (box.top+box.bottom)/2-root.top
  }
  function at(ratio) {
    const rect = view.dom.getBoundingClientRect()
    const top = root.top+area.clientHeight*ratio
    const left = rect.left+Math.min(22,rect.width/2)
    return view.posAtCoords({left,top})?.pos ?? firstAt(view.state.doc.content.size,p=>y(p)>=top-root.top)
  }
  return {y,at}
}

export function capture({editor, area, source, text}) {
  if (!editor && !source) return null
  cancelCorrection?.()
  removeFlash?.()
  const viewport = editor ? area : source
  const height = viewport.clientHeight
  if (!height) return null
  let anchor,head,y,at,map
  if (editor) {
    ;({anchor,head} = editor.state.selection)
    ;({y,at} = pmGeometry(editor,area))
    map = mapOffsets(editor,text)
  } else {
    const metrics = layout(source)
    anchor = source.selectionStart
    head = source.selectionEnd
    if (source.selectionDirection==='backward') [anchor,head]=[head,anchor]
    y = pos => metrics.y(pos)-source.scrollTop
    at = ratio => firstAt(text.length,pos=>y(pos)>=height*ratio)
  }
  const visible = pos => y(pos)>=0 && y(pos)<height
  const focus = visible(head) ? head : visible(anchor) ? anchor : null
  const target = focus ?? at(.32)
  const ratio = clamp(y(target)/height,1)
  if (focus===null && !(Math.min(y(anchor),y(head))<0 && Math.max(y(anchor),y(head))>=height)) anchor = head = target
  if (!editor) return {text,anchor,head,target,ratio}

  const previous = retained.get(editor)
  if (previous && previous.selection.eq(editor.state.selection) && previous.text===text && focus!==null) {
    return {...previous.snapshot,ratio}
  }
  const nodeSelection = editor.state.selection instanceof NodeSelection
  // posAtCoords can return the position *after* a large, indivisible node
  // when the viewport happens to land in its bottom half.
  if (focus===null && anchor===head) {
    const bounds=area.getBoundingClientRect()
    const media=document.elementFromPoint((bounds.left+bounds.right)/2,bounds.top+height*.32)?.closest('.hybrid-node')
    if (media && editor.view.dom.contains(media)) {
      const atom=map.atomAt(editor.view.posAtDOM(media,0,-1),true)
      if (atom) return {text,anchor:atom.start,head:atom.start,target:atom.start,ratio:.32}
    }
  }
  const block = map.atomAt(nodeSelection && focus!==null ? editor.state.selection.from : target,true)
  if (block && (nodeSelection || anchor===head)) {
    return {text,anchor:block.start,head:block.end,target:block.start,ratio}
  }
  return {text,anchor:map.toSource(anchor,anchor<head),head:map.toSource(head,head<anchor),target:map.toSource(target),ratio}
}

// Preserve a matching passage when an external edit inserts or removes preceding lines.
function relocate(before,after,offset) {
  if (before===after) return offset
  for (const radius of [96,32,10]) {
    const from = Math.max(0,offset-radius)
    const snippet = before.slice(from,offset+radius)
    if (!snippet.trim()) continue
    const match = after.indexOf(snippet)
    if (match>=0 && after.indexOf(snippet,match+1)<0) return match+offset-from
  }
  let start=0, end=0
  while (start<Math.min(before.length,after.length) && before[start]===after[start]) start++
  if (offset<=start) return offset
  while (end<before.length-start && end<after.length-start && before[before.length-end-1]===after[after.length-end-1]) end++
  if (offset>=before.length-end) return offset+after.length-before.length
  return Math.min(offset,after.length-end)
}

function flash(viewport,center,height) {
  removeFlash?.()
  const box=viewport.getBoundingClientRect()
  const mark=document.createElement('div')
  mark.className='zh-locate'
  mark.setAttribute('aria-hidden','true')
  const start = Math.max(0,center-height/2)
  const width = Math.min(viewport.clientWidth,880)
  Object.assign(mark.style,{left:`${box.left+(viewport.clientWidth-width)/2}px`,width:`${width}px`,
    top:`${box.top+start}px`,height:`${Math.max(0,Math.min(viewport.clientHeight,center+height/2)-start)}px`})
  document.body.append(mark)
  const clear = () => { mark.remove(); viewport.removeEventListener('scroll',scrolled); removeFlash=null }
  const initial = viewport.scrollTop
  const scrolled = () => { if (Math.abs(viewport.scrollTop-initial)>1) clear() }
  viewport.addEventListener('scroll',scrolled)
  mark.addEventListener('animationend',clear,{once:true})
  removeFlash=clear
}

function setSource(source,anchor,head,target,ratio) {
  const model = layout(source)
  source.focus({preventScroll:true})
  source.setSelectionRange(Math.min(anchor,head),Math.max(anchor,head),anchor>head?'backward':'forward')
  const center=model.y(target)
  source.scrollTop = center-source.clientHeight*ratio
  model.queue?.()
  flash(source,center-source.scrollTop,model.height)
}

export function jumpToLine(source,n) {
  if (!source) return 0
  cancelCorrection?.()
  const lines=layout(source).lines
  const index=clamp(Math.trunc(Number(n)||1)-1,lines.length-1)
  setSource(source,lines[index],lines[index],lines[index],.32)
  return index+1
}

export function restore(snapshot,{editor,area,source,text}) {
  if (!snapshot || (!editor && !source)) return
  cancelCorrection?.()
  const {ratio} = snapshot
  const [anchor,head,target]=['anchor','head','target'].map(key=>relocate(snapshot.text,text,snapshot[key]))
  if (!editor) { setSource(source,anchor,head,target,ratio); return }
  const map = mapOffsets(editor,text), {doc,tr} = editor.state
  const block=map.atomAt(target,false)
  const atom=block && Math.min(anchor,head)>=block.start && Math.max(anchor,head)<=block.end
  const pos=atom ? block.from : map.toVisual(target)
  const a=doc.resolve(map.toVisual(anchor)), b=doc.resolve(map.toVisual(head))
  const selection = atom && NodeSelection.isSelectable(doc.nodeAt(block.from)) ? NodeSelection.create(doc,block.from) :
    anchor===head ? Selection.near(b) : TextSelection.between(a,b)
  editor.view.dispatch(tr.setSelection(selection).setMeta('addToHistory',false))
  retained.set(editor,{selection,text,snapshot:{text,anchor,head,target,ratio}})
  editor.view.focus()
  const controller = new AbortController()
  const {signal}=controller
  let frame, timeout, expected
  function align() {
    if (signal.aborted || editor.isDestroyed || !area.isConnected || editor.state.doc!==doc) return stop()
    const node = atom && editor.view.nodeDOM(pos)
    const mid = node?.getBoundingClientRect ? node.getBoundingClientRect().top-area.getBoundingClientRect().top+14 : pmGeometry(editor,area).y(pos)
    const delta = mid-area.clientHeight*ratio
    const old = area.scrollTop
    area.scrollTop += delta
    expected = area.scrollTop
    if (!timeout || Math.abs(expected-old)>1) flash(area,mid+old-expected,30)
  }
  function queue() { cancelAnimationFrame(frame); frame=requestAnimationFrame(align) }
  const observer = new ResizeObserver(queue)
  function stop() {
    controller.abort()
    observer.disconnect()
    area.classList.remove('zh-correcting')
    clearTimeout(timeout)
    cancelAnimationFrame(frame)
    if (cancelCorrection===stop) cancelCorrection=null
  }
  cancelCorrection=stop
  area.classList.add('zh-correcting')
  for (const type of ['wheel','pointerdown','touchstart','keydown','beforeinput']) area.addEventListener(type,stop,{signal,capture:true,passive:true})
  area.addEventListener('scroll',()=>{if (Math.abs(area.scrollTop-expected)>1) stop()},{signal,passive:true})
  area.addEventListener('load',queue,{signal,capture:true})
  observer.observe(editor.view.dom)
  if (editor.view.dom.parentElement) observer.observe(editor.view.dom.parentElement)
  observer.observe(area)
  align()
  timeout=setTimeout(stop,10000)
  return stop
}
