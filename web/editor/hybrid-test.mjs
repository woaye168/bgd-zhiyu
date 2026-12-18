// Edge integration using a memory-only bundle. Optional file input only returns aggregate counts.
import { chromium } from 'playwright-core'
import { build } from 'vite'
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { resolve } from 'node:path'

const entry=resolve('web/editor/markdown.js')
const {output}=await build({configFile:false,logLevel:'error',plugins:[{
  name:'hybrid-test', transform(code,id) {
    if (id.replaceAll('\\','/')===entry.replaceAll('\\','/')) return code+`\nwindow.openTest = text => {
      window.editor?.destroy(); window.draft=text;
      window.editor=visualDocument(text,true,value=>window.draft=value);
      document.body.replaceChildren(window.editor.options.element);
    }`
  }
}], build:{write:false,rollupOptions:{input:entry}}})
const browser=await chromium.launch({channel:'msedge'})
try {
  const page=await browser.newPage()
  const errors=[]
  page.on('pageerror',e=>errors.push(e.message))
  const bundle=output.find(f=>f.isEntry)
  await page.route('**/*',route=>{
    const url=new URL(route.request().url())
    if (url.host!=='editor.invalid') return route.abort()
    if (url.pathname==='/') return route.fulfill({contentType:'text/html',body:`<script type="module" src="/${bundle.fileName}"></script>`})
    const file=output.find(f=>f.fileName===url.pathname.slice(1))
    if (!file) return route.abort()
    return route.fulfill({contentType:'text/javascript',body:file.code??file.source})
  })
  page.setDefaultTimeout(5000)
  await page.goto('https://editor.invalid/')
  const open=text=>page.evaluate(text=>openTest(text),text)
  const out=()=>page.evaluate(()=>draft)
  const kinds=()=>page.evaluate(()=>editor.getJSON().content.map(n=>n.attrs?.kind||n.type))
  const full='---\ntitle: 示例\n---\n\n# 机甲\n正文 **加粗** 文本\n\n* [ ]   采矿\n  * [X] 归还\n\n|属性|值|\n|---|---|\n|攻击|10|\n\n```mermaid\ngraph TD\nA-->B\n```\n\n![图](./image.png)\n\n$$\nx=1\n$$\n\n<section>测试</section>\n\n::: tip\n提示\n:::\n\n\n完成\n'
  await open(full)
  assert.deepEqual(await kinds(),['yaml','heading','paragraph','taskList','table','mermaid','image','math','html','raw','paragraph'])
  const replace=async(before,after)=>page.evaluate(([before,after])=>{
    let position
    editor.state.doc.descendants((node,pos)=>{if(node.isText&&node.text.includes(before))position=pos+node.text.indexOf(before)})
    if(position===undefined)throw Error('Missing text')
    editor.view.dispatch(editor.state.tr.insertText(after,position,position+before.length))
  },[before,after])
  const rangeCheck=()=>page.evaluate(()=>{
    const ranges=editor.zhiyuRanges()
    let previous=0
    editor.state.doc.forEach((node,pos,i)=>{
      const r=ranges[i]
      if(r.from!==pos || r.to!==pos+node.nodeSize || r.start<previous || r.end>draft.length)throw Error('Invalid node ranges')
      if(node.type.name==='rawBlock' && draft.slice(r.start,r.end)!==node.attrs.raw)throw Error('Invalid raw block source range')
      previous=r.end
    })
    return ranges.length
  })
  await replace('机甲','测试机甲')
  assert.equal(await out(),full.replace('机甲','测试机甲'))
  assert.equal(await rangeCheck(),11)
  await page.evaluate(()=>editor.commands.undo())
  assert.equal(await out(),full)
  await page.locator('input[type=checkbox]').first().click()
  assert.equal(await out(),full.replace('[ ]','[x]'))
  await page.locator('input[type=checkbox]').nth(1).click()
  assert.equal(await out(),full.replace('[ ]','[x]').replace('[X]','[ ]'))
  await rangeCheck()
  const inline='\n\n开头 $x+1$ 与 ![图](./abc.jpg) 以及 <b>标签</b> 结尾\n\n后续\n'
  await open(inline)
  assert.deepEqual(await kinds(),['paragraph','paragraph'])
  assert.equal(await page.locator('.hybrid-inline').count(),3)
  await replace('结尾','换了结尾')
  assert.equal(await out(),inline.replace('结尾','换了结尾'))
  await page.evaluate(()=>editor.commands.undo())
  assert.equal(await out(),inline)
  await page.locator('[data-kind=math] .hybrid-toggle').click()
  await page.locator('.hybrid-source').fill('$y$')
  assert.equal(await out(),inline.replace('$x+1$','$y$'))
  await open('# 顶部\n\n`code`\n\n```js\nlet a=1;\n```\n\n结尾\n')
  await replace('结尾','结尾新内容')
  await rangeCheck()
  assert.equal(await out(),'# 顶部\n\n`code`\n\n```js\nlet a=1;\n```\n\n结尾新内容\n')
  const mixed='- 清单\n- [ ] 一个 **任务**\n- [X] 保留符号\n\n- [ ] 另一个\n- 备注\n'
  await open(mixed)
  assert.deepEqual(await kinds(),['bulletList','taskList','taskList','bulletList'])
  await page.locator('input[type=checkbox]').first().click()
  assert.equal(await out(),mixed.replace('[ ]','[x]'))
  await rangeCheck()
  const toggleAll=()=>page.evaluate(()=>editor.chain().selectAll().toggleTaskList().run())
  await open('前文\n\n甲\n乙\n丙\n\n后文')
  await page.evaluate(()=>{
    const {from,to}=editor.zhiyuRanges()[1]
    editor.chain().setTextSelection({from:from+1,to:to-1}).toggleTaskList().run()
  })
  assert.equal(await out(),'前文\n\n- [ ] 甲\n- [ ] 乙\n- [ ] 丙\n\n后文')
  await page.evaluate(()=>editor.commands.undo())
  assert.equal(await out(),'前文\n\n甲\n乙\n丙\n\n后文')
  const groups='* [X]   完成\n\n- [ ] 继续\n- [ ]\n'
  await open(groups)
  assert.deepEqual(await kinds(),['taskList','taskList'])
  await toggleAll()
  assert.deepEqual(await kinds(),['paragraph','paragraph','paragraph'])
  await page.evaluate(()=>editor.commands.undo())
  assert.equal(await out(),groups)
  await rangeCheck()
  for (const original of ['- [x] 甲\n- [ ] 乙\n- [x] 丙','* [X]   甲\n* [ ] 乙\n* [X]   丙','* [X] 甲\n- [ ] 乙\n+ [x] 丙']) {
    const [first,,last]=original.split('\n')
    await open(original)
    await page.evaluate(()=>{
      let middle
      editor.state.doc.descendants((node,pos)=>{if (node.text==='乙') middle=pos})
      editor.chain().setTextSelection(middle).toggleTaskList().run()
    })
    assert.equal(await out(),`${first}\n\n乙\n\n${last}`)
    await page.evaluate(()=>editor.commands.undo())
    assert.equal(await out(),original)
    await page.evaluate(()=>editor.commands.redo())
    assert.equal(await out(),`${first}\n\n乙\n\n${last}`)
    await open(await out())
    assert.deepEqual(await kinds(),['taskList','paragraph','taskList'])
    await rangeCheck()
  }
  const partial='第一行\n**第二行**\n\n- [x] 完成\n\n最后一段'
  await open(partial)
  await toggleAll()
  const tasks='- [ ] 第一行\n- [ ] **第二行**\n- [x] 完成\n- [ ] 最后一段'
  assert.equal(await out(),tasks)
  await toggleAll()
  assert.equal(await out(),'第一行\n\n**第二行**\n\n完成\n\n最后一段')
  await page.evaluate(()=>editor.commands.undo())
  assert.equal(await out(),tasks)
  await page.evaluate(()=>editor.commands.undo())
  assert.equal(await out(),partial)
  await rangeCheck()
  const duplicate='# 开头\n第一段\n\n\n同名\n\n同名\n\n尾巴\n'
  await open(duplicate)
  await page.evaluate(()=>{
    const pos=editor.zhiyuRanges()[2].from
    editor.commands.insertContentAt(pos,{type:'paragraph',content:[{type:'text',text:'新增'}]})
  })
  assert.ok((await out()).includes('新增\n\n同名\n\n同名'))
  await rangeCheck()
  await page.evaluate(()=>editor.commands.undo())
  assert.equal(await out(),duplicate)
  await page.evaluate(()=>{
    const {from,to}=editor.zhiyuRanges()[2]
    editor.commands.deleteRange({from,to})
  })
  assert.equal((await out()).match(/同名/g).length,1)
  await page.evaluate(()=>editor.commands.undo())
  assert.equal(await out(),duplicate)
  const table='|等级|备注|\n|---|---|\n|1|普通|\n|2|精英|\n'
  await open(table)
  await replace('精英','强化精英怪物')
  const rows=(await out()).split('\n')
  assert.deepEqual(rows.slice(0,3),table.split('\n').slice(0,3))
  assert.ok(rows[3].includes('强化精英怪物'))
  await page.evaluate(()=>editor.commands.undo())
  assert.equal(await out(),table)
  await open('')
  await page.evaluate(()=>editor.commands.insertContent('正文'))
  assert.equal(await out(),'正文')
  if(process.argv[2]) {
    const text=(await readFile(process.argv[2],'utf8')).replace(/^\uFEFF/,'').replace(/\r\n?/g,'\n')
    await open(text)
    await rangeCheck()
    const snapshot=await kinds()
    console.log('Fixture block counts',Object.fromEntries([...new Set(snapshot)].map(t=>[t,snapshot.filter(k=>k===t).length])))
    const exact=await page.evaluate(()=>{
      const original=draft
      editor.view.dispatch(editor.state.tr.insertText('测',1))
      editor.commands.undo()
      return draft===original
    })
    assert.equal(exact,true)
  }
  assert.deepEqual(errors,[])
  console.log('Hybrid editor checks passed')
} finally {await browser.close()}
