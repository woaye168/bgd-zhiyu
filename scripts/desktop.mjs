import { chromium } from 'playwright-core'
import { spawn } from 'node:child_process'
import { join, resolve } from 'node:path'
import { readFile, writeFile } from 'node:fs/promises'
import assert from 'node:assert/strict'
import { createServer } from 'node:http'
import { once } from 'node:events'

// Use only a generated smoke-test directory. Never open the user's normal profile.
const exe = resolve(process.argv[2])
const profile = resolve(process.argv[3])
assert.match(profile, /[\\/]artifacts[\\/]test-[a-f0-9]{32}$/)
const libs = JSON.parse(await readFile(join(profile, 'libraries.json'), 'utf8'))
assert.equal(libs[0].name,'战斗系统')
const api = createServer(async (req,res) => {
  if (req.url === '/v1/models') {
    res.setHeader('Content-Type','application/json')
    res.end(JSON.stringify({data:[{id:'test-a'},{id:'test-b'}]}))
  } else if (req.url === '/v1/chat/completions') {
    let data=''
    for await (const chunk of req) data += chunk
    res.setHeader('Content-Type','text/event-stream')
    const content = '模型响应 ' + JSON.parse(data).model
    res.end('data: '+JSON.stringify({choices:[{delta:{content}}]})+'\n\ndata: [DONE]\n\n')
  } else res.writeHead(404).end()
})
api.listen(0,'127.0.0.1')
await once(api,'listening')
const settings = join(profile,'ai.json')
const originalSettings = await readFile(settings, 'utf8')
const originalLibraries = await readFile(join(profile,'libraries.json'),'utf8')
await writeFile(settings, JSON.stringify({baseUrl:`http://127.0.0.1:${api.address().port}/v1`,apiKey:'',models:['test-a'],embeddingDir:'',rerankerDir:''}))
const processApp = spawn(exe, ['--preview', profile], {stdio:'inherit', env:{...process.env,
  ZHIYU_API_KEY:'',
  WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: '--remote-debugging-port=0'}})
let desktop, browser
try {
  const portFile = join(profile, 'WebView', 'EBWebView', 'DevToolsActivePort')
  let port
  const start = Date.now()
  while (Date.now()-start < 15000) {
    try { port = Number((await readFile(portFile,'utf8')).split('\n')[0]) } catch {}
    if (port) {
      try { desktop = await chromium.connectOverCDP(`http://127.0.0.1:${port}`, {timeout: 2000}); break } catch {}
    }
    await new Promise(resolve=>setTimeout(resolve,200))
  }
  assert.ok(desktop,'WebView2 was not ready')
  const context = desktop.contexts()[0]
  const ui = context.pages()[0] || await context.waitForEvent('page',{timeout:10000})
  ui.setDefaultTimeout(9000)
  const action = name => ui.getByRole('button', {name, exact:true}).click()
  await action('启动站点')
  await ui.getByText('打开站点').waitFor()
  await ui.screenshot({path:join(profile,'manager.png')})
  browser = await chromium.launch({ channel:'msedge' })
  const page = await browser.newPage({viewport:{width:1280,height:800}})
  page.setDefaultTimeout(10000)
  page.on('pageerror',err=>console.error(err.message))
  page.on('console',msg=>{if(msg.type()==='error') console.error(msg.text())})
  await page.goto(`http://127.0.0.1:${libs[0].port}/`)
  await page.locator('.diagram svg').waitFor()
  await page.screenshot({path:join(profile,'reader.png')})
  await page.locator('article a').click()
  await page.getByText('战士',{exact:true}).waitFor()
  await page.keyboard.press('Control+k')
  await page.locator('input').first().fill('基础数值')
  await page.keyboard.press('Enter')
  await page.waitForURL(/#h-2$/)
  const original = await readFile(libs[0].home,'utf8')
  try {
    await writeFile(libs[0].home,'# 自动刷新成功\n')
    await page.locator('article h1').getByText('自动刷新成功').waitFor({timeout:14000})
  } finally { await writeFile(libs[0].home,original) }
  await action('启用 AI')
  await page.getByRole('button',{name:'AI 问答'}).waitFor()
  await action('AI 配置')
  await action('刷新模型')
  await ui.locator('#model-id').selectOption('test-b')
  await ui.screenshot({path:join(profile,'ai.png')})
  await action('保存配置')
  await page.getByRole('button',{name:'AI 问答'}).click()
  await page.waitForFunction(()=>document.querySelector('select[aria-label="选择模型"]')?.value==='test-b')
  await page.locator('.compose textarea').fill('概括本页')
  await page.locator('.compose textarea').press('Enter')
  await page.getByText('模型响应 test-b').waitFor()
  console.log('AI enabled live, model discovery, default selection and streaming passed')
  await action('重启')
  await action('停止')
  await ui.getByRole('button', {name:'启动站点',exact:true}).waitFor()
  console.log('Desktop, reader, CSV, Mermaid, section jump, auto-refresh and lifecycle passed')
} finally {
  api.close()
  await browser?.close()
  await desktop?.close()
  processApp.kill()
  await writeFile(settings,originalSettings)
  await writeFile(join(profile,'libraries.json'),originalLibraries)
}
