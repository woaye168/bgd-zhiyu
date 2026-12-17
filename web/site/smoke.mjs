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
  ]}
  const markdown = '# 游戏项目\n\n[配置](dir/表.csv)\n\n## 设计\n\n$1 + 2$\n\n```mermaid\ngraph TD\n A-->B\n```\n\n```js\nconst x = 1\n```'
  const results = [{id:'a1',title:'导言',snippet:'游戏项目',anchor:'h-2'}]
  await p.route('**/*', async r => {
    const url = new URL(r.request().url())
    if(url.pathname.startsWith('/api/')) {
      const action = url.pathname.slice(5)
      if(action==='doc') return r.fulfill({body:url.searchParams.get('id')==='a2'?'id,title\n1,角色':markdown})
      if(action==='chat') return r.fulfill({contentType:'application/x-ndjson',body:[{text:'依据'},{text:'文档'},{sources:results}].map(x=>JSON.stringify(x)).join('\n')})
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
  await p.click('.ask')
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
  await p.waitForSelector('.assistant a')
  assert.match(await p.innerText('.assistant'), /依据文档/)
  await p.evaluate(() => Object.defineProperty(navigator, 'clipboard', {value:{writeText:async text => { window.copied = text }}}))
  await p.click('.assistant [title=复制]')
  await p.getByText('已复制',{exact:true}).waitFor()
  assert.equal(await p.evaluate(()=>window.copied),'依据文档')
  await p.click('.assistant a')
  assert.equal(await p.locator('.chat.full').count(),0)
  const mdDownload = p.waitForEvent('download')
  await p.click('[title="导出 Markdown"]')
  assert.match((await mdDownload).suggestedFilename(),/\.md$/)
  await p.click('[title=新对话]')
  await p.waitForSelector('.empty')
  await p.click('[title=历史会话]')
  await p.click('.session button:first-child')
  await p.click('[title=重试]')
  await p.click('.confirm button:last-child')
  await p.waitForSelector('.assistant a')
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
    window.emitLine({tool:{id:'1',name:'search_docs',status:'done',summary:'1 篇'}})
    window.emitLine({text:'```mermaid\ngraph TD\n A-->B\n```\n\n~~~js\nconst x = 1\n~~~\n\n'})
  })
  await p.waitForSelector('.assistant .diagram svg')
  assert.equal(await p.locator('.tools>div').count(),1)
  const svg = await p.$('.assistant .diagram svg')
  const code = await p.$('.assistant code')
  await p.evaluate(() => window.emitLine({text:'后续段落\n\n'.repeat(70)}))
  await p.waitForSelector('.assistant p')
  assert.ok(await svg.evaluate(el=>el.isConnected))
  assert.ok(await code.evaluate(el=>el.isConnected))
  await p.hover('.dock>button')
  await p.click('.dock .popover button:first-child')
  await p.waitForSelector('.chat .bottom')
  await p.evaluate(() => window.emitLine({text:'结束测试'}))
  await p.getByText('结束测试').waitFor()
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
  await p.waitForSelector('.assistant a')
  await p.setViewportSize({width:375,height:750})
  await p.click('.assistant a')
  await p.waitForSelector('.ask')
  await p.click('button[aria-label=切换目录]')
  await p.waitForSelector('nav.visible')
  assert.equal(await p.evaluate(()=>document.documentElement.scrollWidth),375)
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
