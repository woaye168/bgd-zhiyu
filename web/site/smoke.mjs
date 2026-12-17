// Run from repository root with `node web/site/smoke.mjs`. No server or real model required.
import { chromium } from 'playwright-core'
import { build } from 'vite'
import vue from '@vitejs/plugin-vue'
import assert from 'node:assert/strict'
const {output} = await build({configFile:false,root:'web',plugins:[vue()],build:{write:false,minify:false,rollupOptions:{input:'web/site/index.html'}},logLevel:'error'})
const browser = await chromium.launch({channel:'msedge',headless:true})
try {
  const p = await browser.newPage()
  p.setDefaultTimeout(5000)
  const errors = []
  p.on('pageerror', e => { errors.push(e.message); console.error(e) })
  const library = {id:'demo',name:'演示库',home:'',revision:'01',ai:true,semantic:true,models:['demo','extra'],sources:[{id:'a',name:'指南'}],docs:[
    {id:'a1',sourceId:'a',path:'README.md',title:'导言'},
    {id:'a2',sourceId:'a',path:'dir/表.csv',title:'表格'},
    {id:'a3',sourceId:'a',path:'dir/参考.md',title:'参考'},
    {id:'t1',sourceId:'a',path:'dir/记录.txt',title:'记录'},
    {id:'d1',sourceId:'a',path:'dir/设计.docx',title:'设计书'},
    {id:'x1',sourceId:'a',path:'dir/道具.xlsx',title:'道具表',sheets:[{name:'道具',count:302},{name:'属性',count:4},{name:'空表',count:0}]},
    {id:'bad',sourceId:'a',path:'dir/损坏.docx',title:'损坏',error:'无法解析此文档'},
  ]}
  const markdown = '# 游戏项目\n\n[配置](dir/表.csv)\n\n## 设计\n\n$1 + 2$\n\n```mermaid\ngraph TD\n A-->B\n```\n\n```js\nconst x = 1\n```'
  const results = [{id:'a1',title:'导言',snippet:'游戏项目',anchor:'h-2'}]
  const answer = '依据文档[1][2]，**中文。**紧跟 **段落。 **文字，这里**“星澜”**继续。\n\n`[3]` 和 [88]、\\[3]、[3](https://example.org/)\n\n```txt\n**代码。**保持原样[3]\n```'
  const sources = [{...results[0],number:1},{...results[0],number:1},
    {...results[0],number:2,anchor:'h-1'}, {number:3,id:'a3',title:'参考',anchor:''}]
  const metrics = {totalMs:2300,firstTextMs:610,requests:2,tools:1,embeddingMs:3,rerankMs:null,inputTokens:120,outputTokens:null,cachedTokens:0}
  const requestedSheets = [], requestedDocs = []
  await p.route('**/*', async r => {
    const url = new URL(r.request().url())
    if(url.pathname.startsWith('/api/')) {
      const action = url.pathname.slice(5)
      if(action==='doc') {
        const id = url.searchParams.get('id')
        requestedDocs.push(id)
        const text = {a2:'id,title\n1,角色',t1:'原始记录\r\n'.repeat(1200)+'**保留标记** <b>不可执行</b>',
          d1:'# 设计书\n\n## 属性\n\n![示意图](media/1.png)\n\n[道具](道具.xlsx#x-0-401)'}
        return r.fulfill({body:text[id] ?? markdown})
      }
      if(action==='image') return r.fulfill({contentType:'image/png',body:Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=','base64')})
      if(action==='sheet') {
        const params = Object.fromEntries(url.searchParams)
        requestedSheets.push(params)
        const sheet = +params.sheet, total = [302,4,0][sheet]
        if (params.row && (+params.row%2===0 || +params.row>total*2)) return r.fulfill({status:404})
        const offset = params.row ? Math.floor((+params.row-1)/300)*150 : +params.offset
        const rows = Array.from({length:Math.min(+params.limit,total-offset)},(_,i) => {
          const number=(offset+i)*2+1
          return {number,cells:[sheet?'属性':'道具','名称'+number,'<b>文本</b>']}
        })
        return r.fulfill({json:{offset,total,rows}})
      }
      const hits = {原文:['t1','t-1201'],属性表:['x1','x-1-5'],设计书:['d1','h-2']}
      const query = url.searchParams.get('q')
      if(action==='search' && hits[query]) {
        const [id,anchor] = hits[query]
        return r.fulfill({json:[{id,title:query,anchor,snippet:'命中正文'}]})
      }
      if(action==='chat') return r.fulfill({contentType:'application/x-ndjson',body:[{text:answer.slice(0,2)},{text:answer.slice(2)},{sources},{metrics}].map(x=>JSON.stringify(x)).join('\n')})
      return r.fulfill({json:({library,revision:library.revision,semantic:results,search:results})[action]})
    }
    const name = url.pathname==='/'?'site/index.html':url.pathname.slice(1)
    const file = output.find(f=>f.fileName===name)
    if(!file) return r.fulfill({status:404})
    const mime = {html:'text/html',js:'text/javascript',css:'text/css',woff2:'font/woff2'}[name.split('.').pop()]
    return r.fulfill({body:file.code??Buffer.from(file.source),contentType:mime})
  })
  await p.goto('http://localhost/')
  await p.click('.welcome a')
  await p.waitForSelector('.katex')
  await p.click('.diagram svg')
  await p.waitForSelector('.stage svg')
  assert.match(await p.textContent('.stage svg .node'),/A/)
  for (const format of ['SVG', 'PNG']) {
    const download = p.waitForEvent('download')
    await p.getByRole('button',{name:format}).click()
    assert.equal((await download).suggestedFilename(), 'diagram.' + format.toLowerCase())
  }
  await p.keyboard.press('Escape')
  await p.click('article a')
  await p.waitForSelector('.csv td')
  assert.match(await p.innerText('.csv'), /角色/)
  await p.keyboard.press('Control+k')
  await p.fill('.finder input','游戏')
  await p.click('.results a')
  await p.waitForSelector('#h-2')
  assert.match(p.url(),/doc=a1#h-2/)
  await p.getByRole('button',{name:'问星澜'}).click()
  await p.getByText('你好，我是星澜').waitFor()
  assert.equal(await p.getAttribute('.compose textarea','placeholder'),'向星澜提问…')
  await p.click('[title=拉高窗口]')
  await p.waitForSelector('.chat.tall')
  await p.click('[title=全屏]')
  await p.waitForSelector('.chat.full')
  await p.click('[title=选择模型]')
  await p.locator('.models .popover button').last().click()
  await p.fill('textarea','问题')
  const request = p.waitForRequest('**/api/chat')
  await p.press('textarea','Enter')
  assert.equal((await request).postDataJSON().model,'extra')
  await p.waitForSelector('.assistant .citation')
  assert.equal(await p.locator('.assistant .citation').count(),2)
  assert.match(await p.locator('.citation').first().getAttribute('title'),/README.md/)
  assert.equal(await p.locator('.references button[aria-expanded=false]').count(),2)
  assert.match(await p.locator('.references button').first().innerText(),/引用出处 · 1 篇文档 · 2 处/)
  assert.match(await p.locator('.references button').last().innerText(),/检索过的资料 · 1 篇文档 · 1 处/)
  assert.deepEqual((await p.locator('.assistant .markdown strong').allTextContents()).map(s=>s.trim()),['中文。','段落。','“星澜”'])
  assert.match(await p.innerText('.assistant pre code'),/\*\*代码。\*\*保持原样\[3\]/)
  await p.click('.progress button')
  assert.match(await p.innerText('.metrics'),/610 毫秒/)
  assert.doesNotMatch(await p.innerText('.metrics'),/重排序|输出 Token/)
  assert.match(await p.innerText('.metrics'),/缓存命中 Token\s*0/)
  assert.match(await p.innerText('.metrics'),/缓存未命中 Token\s*120/)
  assert.match(await p.innerText('.metrics'),/缓存命中率\s*0%/)
  await p.click('.progress button')
  await p.locator('.references button').first().click()
  assert.equal(await p.locator('.fold.shown .sources a').count(),2)
  assert.match(await p.innerText('.assistant'), /依据文档/)
  await p.evaluate(() => Object.defineProperty(navigator, 'clipboard', {value:{writeText:async text => { window.copied = text }}}))
  await p.click('.assistant [title=复制]')
  await p.getByText('已复制',{exact:true}).waitFor()
  assert.equal(await p.evaluate(()=>window.copied),answer)
  await p.locator('.assistant .citation').nth(1).click()
  assert.match(p.url(),/#h-1$/)
  assert.equal(await p.locator('.chat.full').count(),0)
  const mdDownload = p.waitForEvent('download')
  await p.click('[title="导出 Markdown"]')
  assert.match((await mdDownload).suggestedFilename(),/^星澜问答-.*\.md$/)
  await p.click('[title=新对话]')
  await p.waitForSelector('.empty')
  await p.click('[title=历史会话]')
  await p.click('.session button:first-child')
  await p.click('[title=重试]')
  await p.click('.confirm button:last-child')
  await p.waitForSelector('.assistant .citation')
  await p.evaluate(() => {
    const realFetch = window.fetch
    window.fetch = (url, options) => {
      if (url !== '/api/chat') return realFetch(url, options)
      return Promise.resolve(new Response(new ReadableStream({start(controller){
        options.signal.addEventListener('abort', () => controller.error(options.signal.reason))
        window.emitLine = item => controller.enqueue(new TextEncoder().encode(JSON.stringify(item)+'\n'))
        window.emitLine({stage:'处理问题'})
        window.emitLine({tool:{id:'1',name:'search_docs',status:'running'}})
      }})))
    }
  })
  await p.fill('textarea','后续问题')
  await p.press('textarea','Enter')
  await p.waitForSelector('.tools .spin')
  await p.evaluate(() => {
    window.emitLine({tool:{id:'1',name:'search_docs',status:'done',summary:'1 篇',elapsedMs:75}})
    window.emitLine({text:'```mermaid\ngraph TD\n A-->B\n```\n\n~~~js\nconst x = 1\n~~~\n\n'})
  })
  await p.waitForSelector('.assistant .diagram svg')
  assert.equal(await p.locator('.tools>div').count(),1)
  const svg = await p.$('.assistant .diagram svg')
  assert.match(await p.innerText('.tools'),/75 毫秒/)
  const code = await p.$('.assistant:last-child code')
  await p.evaluate(() => window.emitLine({text:'后续段落\n\n'.repeat(160)}))
  await p.waitForSelector('.assistant:last-child p')
  const completedParagraph = await p.$('.assistant:last-child p')
  assert.ok(await svg.evaluate(el=>el.isConnected))
  assert.ok(await code.evaluate(el=>el.isConnected))
  await p.hover('.dock>button')
  await p.click('.dock .popover button:first-child')
  await p.waitForSelector('.chat .bottom')
  await p.evaluate(() => window.emitLine({text:'结束测试'}))
  await p.getByText('结束测试').waitFor()
  assert.ok(await completedParagraph.evaluate(el=>el.isConnected))
  assert.ok(await p.locator('.chat .feed').evaluate(el=>el.scrollTop<50))
  await p.click('.chat .bottom')
  await p.click('[aria-label=停止生成]')
  await p.getByText('已停止生成').waitFor()
  await p.locator('[title=退回到输入框]').last().click()
  await p.click('.confirm button:last-child')
  assert.equal(await p.inputValue('textarea'),'后续问题')
  await p.press('textarea','Enter')
  await p.waitForSelector('.tools .spin')
  await p.click('[aria-label=停止生成]')
  await p.locator('[title=删除该条及后续消息]').last().click()
  await p.click('.confirm button:last-child')
  assert.equal(await p.locator('.question').count(),1)
  await p.reload()
  await p.click('.theme')
  await p.click('.ask')
  assert.equal(await p.innerText('.models b'),'extra')
  await p.waitForSelector('.assistant .citation')
  assert.equal(await p.locator('.references button[aria-expanded=false]').count(),2)
  await p.setViewportSize({width:375,height:750})
  await p.locator('.references button').first().click()
  await p.locator('.sources a').first().click()
  await p.waitForSelector('.ask')
  await p.click('button[aria-label=切换目录]')
  await p.waitForSelector('nav.visible')
  assert.equal(await p.evaluate(()=>document.documentElement.scrollWidth),375)
  await p.evaluate(() => {
    const old = [{role:'user',content:'旧问题'}, {role:'assistant',content:'过去的回答[1]', sources:[{id:'a1',title:'导言',anchor:'h-2'}]}]
    localStorage.setItem('zhiyu:chat:demo', JSON.stringify([old]))
  })
  await p.reload()
  await p.click('.ask')
  await p.getByText('过去的回答[1]').waitFor()
  assert.equal(await p.locator('.citation').count(),0)
  assert.match(await p.innerText('.references button'),/检索过的资料/)
  assert.equal(await p.getAttribute('.references button','aria-expanded'),'false')
  await p.click('[title=关闭问答]')
  async function search(q) {
    await p.keyboard.press('Control+k')
    await p.fill('.finder input',q)
    await p.click('.results a')
  }
  await search('原文')
  await p.waitForSelector('.txt #t-1201.target')
  assert.match(await p.innerText('.txt .target'),/\*\*保留标记\*\* <b>不可执行<\/b>/)
  await search('设计书')
  await p.waitForSelector('article #h-2')
  assert.match(await p.getAttribute('article img','src'),/id=d1&path=media%2F1.png/)
  await p.click('article a')
  await p.waitForSelector('.sheet-grid #x-0-401.target')
  assert.equal(requestedSheets[0].row,'401')
  assert.equal(requestedSheets[0].limit,'150')
  assert.equal(await p.locator('.sheet-grid tbody tr').count(),150)
  await p.click('.pager [title=下一页]')
  await p.waitForSelector('#x-0-601')
  assert.equal(requestedSheets.at(-1).offset,'300')
  await p.click('.pager [title=上一页]')
  await p.waitForSelector('#x-0-301')
  await p.click('.tabs a:nth-child(2)')
  await p.waitForSelector('#x-1-1')
  await p.fill('[aria-label=工作表行号]','2')
  await p.click('.sheet-tools form button')
  await p.getByText('未找到第 2 行',{exact:false}).waitFor()
  await p.fill('[aria-label=工作表行号]','3')
  await p.click('.sheet-tools form button')
  await p.waitForSelector('#x-1-3.target')
  await search('属性表')
  await p.waitForSelector('#x-1-5.target')
  await p.evaluate(() => Object.defineProperty(navigator, 'clipboard', {value:{writeText:async text => { window.copied = text }}}))
  await p.click('#x-1-5 [title="复制 B5"]')
  assert.equal(await p.evaluate(()=>window.copied),'名称5')
  assert.equal(await p.evaluate(()=>document.documentElement.scrollWidth),375)
  await p.click('.tabs a:nth-child(3)')
  await p.getByText('此工作表为空。').waitFor()
  assert.ok(!requestedDocs.includes('x1'))
  await p.goto('http://localhost/?doc=bad')
  await p.getByText('无法解析此文档',{exact:false}).waitFor()
  assert.ok(!requestedDocs.includes('bad'))
  library.local = false
  library.models = []
  sources[0] = {number:1,id:'x1',title:'道具',anchor:'x-0-401'}
  sources[2] = {number:2,id:'t1',title:'记录',anchor:'t-1201'}
  metrics.cachedTokens = 30
  await p.goto('http://reader.test/?doc=d1')
  await p.click('.ask')
  assert.equal(await p.locator('[title=选择模型]').count(),0)
  await p.getByText('默认模型').waitFor()
  await p.getByText('你好，我是星澜').waitFor()
  await p.fill('textarea','局域网')
  const lanRequest = p.waitForRequest('**/api/chat')
  await p.press('textarea','Enter')
  assert.equal('model' in (await lanRequest).postDataJSON(),false)
  await p.waitForSelector('.citation')
  await p.click('.progress button')
  assert.match(await p.innerText('.metrics'),/缓存命中率\s*25%/)
  assert.match(await p.innerText('.metrics'),/缓存未命中 Token\s*90/)
  await p.locator('.citation').first().click()
  await p.waitForSelector('#x-0-401.target')
  await p.click('.ask')
  await p.locator('.citation').last().click()
  await p.waitForSelector('#t-1201.target')
  library.revision = '02'
  library.ai = library.semantic = false
  await p.waitForSelector('.ask',{state:'detached',timeout:6500})
  library.revision = '03'
  library.ai = library.semantic = true
  await p.waitForSelector('.ask',{timeout:6500})
  await p.click('.ask')
  await p.getByText('局域网',{exact:true}).waitFor()
  metrics.cachedTokens = null
  await p.click('[title=新对话]')
  await p.fill('textarea','无统计')
  await p.press('textarea','Enter')
  await p.waitForSelector('.citation')
  await p.click('.progress button')
  assert.doesNotMatch(await p.innerText('.metrics'),/缓存命中率|缓存未命中/)
  library.home = 'custom'
  library.docs.push({id:'custom',sourceId:'__home',path:'首页.md',title:'独立首页'})
  library.ai = false
  await p.goto('http://localhost/')
  await p.waitForSelector('article h1')
  assert.match(await p.title(), /独立首页/)
  assert.equal(await p.locator('.ask').count(),0)
  assert.deepEqual(errors,[])
  console.log('Reader checks passed')
} finally { await browser.close() }
