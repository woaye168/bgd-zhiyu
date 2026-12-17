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
  const library = {id:'demo',name:'演示库',home:'',revision:'01',ai:true,semantic:true,models:['demo'],sources:[{id:'a',name:'指南'}],docs:[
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
  await p.fill('textarea','问题')
  await p.press('textarea','Enter')
  await p.waitForSelector('.assistant a')
  assert.match(await p.innerText('.assistant'), /依据文档/)
  await p.reload()
  await p.click('.ask')
  await p.waitForSelector('.assistant a')
  await p.click('.assistant a')
  await p.setViewportSize({width:375,height:750})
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
