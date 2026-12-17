// Synthetic long-document regression. Build the real editor modules entirely in memory.
import assert from 'node:assert/strict'
import {build} from 'vite'
import {chromium} from 'playwright-core'
import {resolve} from 'node:path'

const entry = resolve('web/editor/position-fixture.js')
const {output} = await build({configFile:false,logLevel:'error',plugins:[{
  name:'position-fixture',resolveId(id){if(id===entry)return entry},load(id){
    if(id===entry)return `import './style.css'; import * as position from './position.js'; import {visualDocument} from './markdown.js'; window.fixture={...position,visualDocument}`
  }
}],build:{write:false,rollupOptions:{input:entry}}})
const browser = await chromium.launch({channel:'msedge'})
try {
  const page=await browser.newPage({viewport:{width:820,height:565}})
  const errors=[]
  page.on('pageerror',error=>errors.push(error.message))
  await page.route('**/*',route=>{
    const path=new URL(route.request().url()).pathname.slice(1)
    if(!path)return route.fulfill({contentType:'text/html',body:`<!doctype html><meta charset="utf-8">${output.filter(item=>item.fileName.endsWith('.css')).map(item=>`<link rel="stylesheet" href="/${item.fileName}">`).join('')}<div id="app"><header></header><main></main><footer></footer></div><script type="module" src="/${output.find(item=>item.isEntry).fileName}"></script>`})
    const item=output.find(file=>file.fileName===path)
    if(!item)return route.fulfill({status:404})
    return route.fulfill({contentType:path.endsWith('.css')?'text/css':'text/javascript',body:item.code??item.source})
  })
  await page.goto('https://position.invalid/')
  await page.waitForFunction(()=>window.fixture)
  await page.evaluate(async()=>{
    const {capture,restore,gutter,jumpToLine,visualDocument}=window.fixture
    const check=(ok,label)=>{if(!ok)throw Error(label)}
    const next=()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)))
    const area=document.querySelector('main')
    const entries=Array.from({length:230},(_,i)=>`## 第 ${i} 节\n\n第 ${i} 段。${'这段文本包含字母 abc、数字 123 和中文，检查长行自动换行对齐。'.repeat(i%6+1)}`)
    const rows=Array.from({length:80},(_,i)=>`| 道具 ${i} | 积分 ${i} |`)
    entries.splice(115,0,'![独立图片](test.png)','```mermaid\ngraph TD\nA-->B\n```','| 名称 | 数量 |\n| --- | --- |\n| 单元甲 | 456 |\n| 单元乙 | 789 |\n'+rows.join('\n'),'图示 ![说明](icon.png) 后文')
    entries.push('普通文字 **独有粗体** 相邻文本')
    let text=entries.join('\n\n')+'\n', editor,source,clear
    function context(){return {area,editor,source,text}}
    function raw(snapshot){
      editor?.destroy(); editor=null
      clear?.()
      source=document.createElement('textarea'); source.value=text
      area.replaceChildren(source); clear=gutter(source)
      if(snapshot)restore(snapshot,context())
    }
    function visual(snapshot){
      clear?.();clear=null;source=null
      editor?.destroy()
      editor=visualDocument(text,true,()=>{})
      const paper=document.createElement('div'); paper.className='paper'
      area.replaceChildren(paper); paper.append(editor.view.dom)
      if(snapshot)restore(snapshot,context())
    }
    function lineAt(pos){return text.slice(0,pos).split('\n').length}
    function range(label){const n=text.indexOf(label);check(n>=0,'missing fixture');return [n,n+label.length]}
    function select(label){const [a,b]=range(label);jumpToLine(source,lineAt(a));source.setSelectionRange(a,b,'backward')}
    function screenY(){return editor.view.coordsAtPos(editor.state.selection.from).top-area.getBoundingClientRect().top}
    raw()
    const target=range('第 175 段')[0]
    const n=lineAt(target)
    check(jumpToLine(source,n)===n && source.selectionStart===target,'line jump')
    await next()
    const number=document.querySelector('.zh-gutter .current')
    check(number?.textContent===String(n),'active gutter '+number?.textContent)
    check(Math.abs(number.getBoundingClientRect().top-area.getBoundingClientRect().top-area.clientHeight*.32)<25,'wrapped line offset')
    check(document.querySelectorAll('.zh-gutter span').length<60,'virtual gutter')
    const css=getComputedStyle(source)
    const mirrorHeight=document.querySelector('.zh-mirror').getBoundingClientRect().height
    check(Math.abs(mirrorHeight+parseFloat(css.paddingTop)+parseFloat(css.paddingBottom)-source.scrollHeight)<2,`native wrap height ${mirrorHeight} vs ${source.scrollHeight}`)
    check(jumpToLine(source,1e6)===text.split('\n').length && source.selectionStart===text.length,'last line clamp')
    check(Math.abs(source.scrollHeight-source.clientHeight-source.scrollTop)<3,'native textarea and mirror diverged')
    select('第 175 段')
    visual(capture(context()))
    const firstY=screenY(), firstScroll=area.scrollTop, firstFlash=!!document.querySelector('.zh-locate')
    await next()
    check(editor.state.doc.textBetween(editor.state.selection.from,editor.state.selection.to)==='第 175 段','backward text selection')
    check(screenY()>0 && screenY()<area.clientHeight,'visual target offscreen')
    check(document.querySelector('.zh-locate'),`flash initial ${firstFlash} y=${firstY}/${screenY()} scroll=${firstScroll}/${area.scrollTop}`)
    await next();await next()
    const before=firstY
    const spacer=document.createElement('div'); spacer.style.height='210px'
    document.querySelector('.paper').prepend(spacer)
    await next();await next()
    check(Math.abs(before-screenY())<4,`layout shift correction ${before}/${screenY()} active=${area.className}`)
    area.dispatchEvent(new WheelEvent('wheel',{bubbles:true}))
    area.scrollTop=1350
    await next()
    check(!area.classList.contains('zh-correcting'),'wheel should cancel correction')
    spacer.style.height='510px'
    await next();await next()
    const moved=capture(context())
    check(moved.target<target/3 && moved.target>0,'offscreen visual cursor ignored')
    raw(moved)
    source.scrollTop=source.scrollHeight*.76
    const scrolled=capture(context())
    check(scrolled.target>text.length*.65 && scrolled.target<text.length*.9,'offscreen source cursor ignored')
    select('积分 76')
    visual(capture(context()))
    check(editor.state.doc.textBetween(editor.state.selection.from,editor.state.selection.to)==='积分 76' && screenY()>0 && screenY()<area.clientHeight,'deep table row')
    raw(capture(context()))
    select('单元乙')
    visual(capture(context()))
    check(editor.state.doc.textBetween(editor.state.selection.from,editor.state.selection.to)==='单元乙','table cell selection')
    editor.commands.setTextSelection(editor.state.selection.from+1)
    const original=capture(context())
    check(original.head===text.indexOf('单元乙')+1,'table to source')
    text='新增段落\n\n'.repeat(36)+text
    raw(original)
    check(source.selectionStart===text.indexOf('单元乙')+1,'rebase after inserted paragraphs')
    for (const [label,kind] of [['独立图片','image'],['graph TD','mermaid'],['说明','image']]) {
      select(label)
      visual(capture(context()))
      const node=editor.state.selection.node
      check(node?.attrs.kind===kind,'wrong node for '+label)
      raw(capture(context()))
      check(source.value.slice(source.selectionStart,source.selectionEnd)===label,'media round-trip '+label)
    }
    visual()
    const picture=document.querySelector('.hybrid-block[data-kind=image]')
    picture.style.height='1350px'
    area.scrollTop+=picture.getBoundingClientRect().top-area.getBoundingClientRect().top+760
    const middle=capture(context())
    check(middle.target===text.indexOf('![独立图片]'),`oversized media offset ${middle.target} expected ${text.indexOf('![独立图片]')}`)
    raw(middle)
    visual()
    editor.state.doc.descendants((node,pos)=>{
      if (node.text==='独有粗体') editor.commands.setTextSelection({from:pos,to:pos+node.text.length})
    })
    area.scrollTop=area.scrollHeight
    const marked=capture(context())
    check(text.slice(marked.anchor,marked.head)==='独有粗体','exclude adjacent formatting marks')
    raw(marked)
    clear()
    check(!document.querySelector('.zh-gutter,.zh-mirror'),'cleanup')
  })
  assert.deepEqual(errors,[])
  console.log('Editor position checks passed: wrapped source, viewport, selection, table, media, external reload and layout changes')
} finally { await browser.close() }
