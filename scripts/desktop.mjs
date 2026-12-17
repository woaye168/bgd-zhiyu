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
let documents, checkedBoth = false
const api = createServer(async (req,res) => {
  if (req.url === '/v1/models') {
    res.setHeader('Content-Type','application/json')
    res.end(JSON.stringify({data:[{id:'test-a'},{id:'test-b'}]}))
  } else if (req.url === '/v1/responses') {
    let data=''
    for await (const chunk of req) data += chunk
    res.setHeader('Content-Type','text/event-stream')
    const {input,model,store} = JSON.parse(data)
    assert.equal(store,false)
    const tools = input.filter(m=>m.type==='function_call_output')
    const n = tools.length
    const doc = documents.find(d=>d.path.endsWith(n===0?'.md':'.csv'))
    const answer = `战士的基础攻击力为 **78**，详见属性表 [2]。`
    const item = n<2 ? {id:`fc_${n}`,call_id:`call_${n}`,type:'function_call',
      name:n===0?'get_doc':'search_csv',arguments:JSON.stringify(n===0?{id:doc.id}:{id:doc.id,query:'战士'})
    } : {id:'msg_1',type:'message',role:'assistant',content:[{type:'output_text',text:answer}]}
    if (n===2) checkedBoth = model==='test-b' && tools[0].output.includes('角色设计') && tools[1].output.includes('战士') && tools[1].output.includes('78')
    const event=(type,fields)=>res.write(`event: ${type}\ndata: ${JSON.stringify({type,...fields})}\n\n`)
    if(n===2) event('response.output_text.delta',{delta:answer,output_index:0,content_index:0,item_id:item.id})
    event('response.output_item.done',{item,output_index:0})
    event('response.completed',{response:{status:'completed',output:[item],usage:{input_tokens:98,output_tokens:26}}})
    res.end()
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
  const base=`http://127.0.0.1:${libs[0].port}/`
  const libInfo=async()=> (await fetch(base+'api/library')).json()
  documents=(await libInfo()).docs
  await page.goto(base)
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
  await page.locator('article h1').getByText('角色设计').waitFor({timeout:14000})
  const toggle=async(name,enabled)=>{
    const el=ui.getByRole('switch',{name,exact:true})
    if(await el.isChecked()!==enabled) await el.click()
    await ui.waitForFunction(([name,enabled])=>[...document.querySelectorAll('.toggle-group label')].some(l=>l.textContent.trim()===name&&l.querySelector('input').checked===enabled),[name,enabled])
  }
  const revision=(await libInfo()).revision
  await toggle('局域网访问',true)
  await toggle('局域网访问',false)
  await toggle('自动刷新',false)
  await toggle('自动刷新',true)
  assert.equal((await libInfo()).revision,revision)
  await toggle('AI 问答',false)
  assert.equal((await libInfo()).ai,false)
  await toggle('AI 问答',true)
  await page.locator('.ask').waitFor()
  await action('应用设置')
  await ui.screenshot({path:join(profile,'settings.png')})
  await action('AI 配置')
  await action('刷新模型')
  await ui.locator('#model-id').fill('test-b')
  await ui.locator('#model-id').press('Tab')
  await ui.screenshot({path:join(profile,'ai.png')})
  await action('保存配置')
  await ui.locator('nav button').first().click()
  await page.locator('.ask').click()
  await page.locator('.models').getByText('test-b').waitFor()
  await page.locator('.chat textarea').fill('参考角色设计，战士攻击力是多少？')
  await page.locator('.chat textarea').press('Enter')
  await page.locator('.chat strong').getByText('78',{exact:true}).or(page.locator('.chat strong').filter({hasText:'78'})).first().waitFor()
  assert.ok(checkedBoth,'工具未能同时读取 Markdown 与 CSV')
  await page.screenshot({path:join(profile,'chat.png')})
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
