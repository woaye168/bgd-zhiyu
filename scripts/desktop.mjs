import { chromium } from 'playwright-core'
import { spawn } from 'node:child_process'
import { join, resolve } from 'node:path'
import { readFile, writeFile, copyFile, mkdir, rmdir } from 'node:fs/promises'
import assert from 'node:assert/strict'
import { createServer } from 'node:http'
import { once } from 'node:events'

// Use only a generated smoke-test directory. Never open the user's normal profile.
const exe = resolve(process.argv[2])
const profile = resolve(process.argv[3])
const realLan = process.argv[4] === '--real-lan'
assert.match(profile, /[\\/]artifacts[\\/]runs[\\/][a-f0-9]{32}[\\/]profile$/)
assert.equal(exe,resolve(profile,'../build/Zhiyu.exe'))
const libs = JSON.parse(await readFile(join(profile, 'libraries.json'), 'utf8'))
assert.equal(libs[0].name,'战斗系统')
let documents, checkedBoth = false, requestedModel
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
    requestedModel=model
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
const sourceDir=libs[0].sources[0].path
assert.ok(resolve(sourceDir).startsWith(profile+'\\'))
const notes=join(sourceDir,'笔记.md')
libs[1].sources.push({name:'共用笔记',id:'2a1d30db96fb4ecf994a96b75e8f730a',path:notes,enabled:true})
libs[1].autoRefresh=false
await writeFile(join(profile,'libraries.json'),JSON.stringify(libs))
await writeFile(settings, JSON.stringify({baseUrl:`http://127.0.0.1:${api.address().port}/v1`,apiKey:'',models:['test-a'],embeddingDir:'',rerankerDir:''}))
const processApp = spawn(exe, [realLan ? '--preview-lan' : '--preview', profile], {stdio:'inherit', env:{...process.env,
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
  for(const f of ['guide.docx','skills.xlsx']) await copyFile(join('tests/Content/Samples',f),join(sourceDir,f))
  await writeFile(join(sourceDir,'规则.txt'),'奖励规则\n见习术士额外获得 7 点法力。')
  await writeFile(join(sourceDir,'笔记.md'),'# 测试笔记\n\n这是一份文档。\n')
  await action('文件列表')
  const fixture = libs[0].home
  const initial = await readFile(fixture,'utf8')
  try {
    const row=ui.locator('.browser tbody tr').filter({hasText:'README.md'})
    await row.waitFor()
    await ui.screenshot({path:join(profile,'files.png')})
    const windowReady=context.waitForEvent('page',{timeout:15000})
    await row.dblclick()
    const editor=await windowReady
    editor.setDefaultTimeout(10000)
    const source=editor.getByRole('textbox',{name:'Markdown 源码'})
    await editor.locator('.tiptap .hybrid-node[data-kind=mermaid] svg').waitFor({timeout:15000})
    await editor.keyboard.press('Control+g')
    await editor.locator('#goto-line').fill('3')
    await editor.getByRole('button',{name:'跳转',exact:true}).click()
    await editor.locator('.zh-gutter .current').getByText('3',{exact:true}).or(editor.locator('.zh-gutter .current').filter({hasText:/^3$/})).first().waitFor()
    assert.equal(await source.evaluate(el=>el.value.slice(0,el.selectionStart).split('\n').length),3)
    await editor.getByRole('button',{name:'所见即所得',exact:true}).click()
    await editor.locator('.tiptap h2').waitFor()
    await editor.getByRole('button',{name:'源码',exact:true}).click()
    assert.equal(await source.evaluate(el=>el.value.slice(0,el.selectionStart).split('\n').length),3)
    assert.equal(await readFile(fixture,'utf8'),initial)
    await source.fill('# 本机尚未保存')
    await writeFile(fixture,'# 外部修改\n')
    await editor.getByText('查看差异',{exact:true}).first().waitFor()
    assert.equal(await readFile(fixture,'utf8'),'# 外部修改\n')
    assert.match(await source.inputValue(),/本机尚未保存/)
    await editor.screenshot({path:join(profile,'conflict.png')})
    await editor.getByRole('button',{name:'查看差异',exact:true}).first().click()
    await editor.locator('dialog[open] .diff').getByText('# 外部修改',{exact:false}).first().waitFor()
    const overwrite = editor.getByRole('button',{name:'仍然覆盖',exact:true}).last()
    if(process.env.ZHIYU_TEST_KEYBOARD) await overwrite.press('Enter')
    else await overwrite.click()
    await editor.waitForFunction(()=>window.zhiyuDirty===false,null,{polling:150}).catch(async error=>{
      console.error('Editor state',await editor.locator('body').innerText(),await readFile(fixture,'utf8'))
      throw error
    })
    assert.match(await readFile(fixture,'utf8'),/本机尚未保存/)
    await writeFile(fixture,'# 外部重载\n')
    await editor.waitForFunction(()=>document.body.innerText.includes('外部重载')||document.querySelector('textarea')?.value.includes('外部重载'))
  } finally {await writeFile(fixture,initial)}
  await action('返回知识库')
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
    await ui.bringToFront()
    const el=ui.getByRole('switch',{name,exact:true})
    if(await el.isChecked()!==enabled) await el.click()
    await ui.waitForFunction(([name,enabled])=>[...document.querySelectorAll('.toggle-group label')].some(l=>l.textContent.trim()===name&&l.querySelector('input').checked===enabled),[name,enabled])
  }
  const revision=(await libInfo()).revision
  await toggle('局域网访问',true)
  const addresses = await ui.locator('.address code').allTextContents()
  const lan = addresses[1]
  assert.ok(lan,'Guest endpoint was not created')
  if (!realLan) assert.deepEqual(addresses,[base,`http://127.0.0.2:${libs[0].port}/`])
  {
    const guest=await (await fetch(lan+'api/library')).json()
    assert.equal(guest.local,false)
    assert.equal(guest.ai,true)
    assert.deepEqual(guest.models,[])
    const ask=()=>fetch(lan+'api/chat',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({model:'test-b',messages:[{role:'user',content:'测试问答'}]})})
    const result = await ask()
    assert.ok((await result.text()).includes('metrics'))
    assert.equal(requestedModel,'test-a')
    await action('局域网设置')
    const permission=ui.getByRole('switch',{name:'允许局域网使用星澜'})
    await permission.click()
    const deadline=Date.now()+5000
    while ((await (await fetch(lan+'api/library')).json()).ai && Date.now()<deadline) await new Promise(r=>setTimeout(r,100))
    assert.equal((await ask()).status,403)
    assert.equal((await libInfo()).ai,true)
    console.log(`${realLan ? 'LAN' : 'Loopback guest'} model restriction, hidden settings and live revocation passed`)
  }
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
  const closeMode = ui.getByLabel('关闭主窗口时',{exact:true})
  const login = ui.getByLabel('登录 Windows 时',{exact:true})
  const restore = ui.getByRole('switch',{name:'启动知屿时恢复上次运行的站点'})
  assert.equal(await closeMode.inputValue(),'false')
  assert.equal(await login.inputValue(),'off')
  assert.equal(await restore.isChecked(),false)
  await closeMode.selectOption('true')
  await login.selectOption('background') // --preview never touches the real Run key.
  await restore.click()
  await ui.waitForFunction(()=>document.querySelector('.startup input')?.checked)
  assert.equal(await login.inputValue(),'background')
  const running = async()=>JSON.parse(await readFile(join(profile,'preferences.json'),'utf8')).running
  assert.deepEqual(await running(),[libs[0].id])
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
  const locate=async(query,file,anchor)=>{
    const results=await (await fetch(base+'api/search?q='+encodeURIComponent(query))).json()
    const doc=documents.find(d=>d.path===file)
    const hit=results.find(x=>x.id===doc.id)
    assert.equal(hit?.anchor,anchor)
    await page.goto(`${base}?doc=${doc.id}#${anchor}`)
    await page.locator('#'+anchor).waitFor()
  }
  await locate('见习术士额外','规则.txt','t-2')
  await locate('山谷精灵','skills.xlsx','x-1-821')
  await page.locator('.workbook tr.target').getByText('山谷精灵').waitFor()
  await page.locator('.workbook .tabs a').first().click()
  await page.locator('.workbook').getByText('疾风').waitFor()
  await page.screenshot({path:join(profile,'workbook.png')})
  await locate('SKILL_1024','guide.docx','h-2')
  await page.waitForFunction(()=>document.querySelector('article img')?.naturalWidth===8)
  await page.screenshot({path:join(profile,'word.png')})
  assert.deepEqual(await (await fetch(base+'api/search?q='+encodeURIComponent('仅限内部'))).json(),[])
  await ui.locator('nav button').nth(1).click()
  await action('启动站点')
  await ui.getByText('打开站点').waitFor()
  assert.deepEqual(await running(),libs.map(lib=>lib.id))
  await ui.locator('nav button').first().click()
  await action('文件列表')
  const openEditor=context.waitForEvent('page',{timeout:15000})
  const note=ui.locator('.browser tbody tr').filter({hasText:'笔记.md'})
  await note.dblclick()
  const visual=await openEditor
  const paper=visual.locator('.tiptap')
  await paper.waitFor({timeout:12000})
  await paper.click()
  await visual.keyboard.press('Control+End')
  await visual.keyboard.insertText('同步验证内容')
  await visual.keyboard.press('Control+s')
  await visual.waitForFunction(()=>window.zhiyuDirty===false,null,{polling:150,timeout:10000})
  await visual.screenshot({path:join(profile,'visual.png')})
  assert.match(await readFile(notes,'utf8'),/同步验证内容/)
  for(const lib of libs) {
    const end=Date.now()+5000
    let hits=[]
    do {
      hits=await (await fetch(`http://127.0.0.1:${lib.port}/api/search?q=`+encodeURIComponent('同步验证内容'))).json()
      if(hits.length) break
      await new Promise(r=>setTimeout(r,100))
    } while(Date.now()<end)
    assert.ok(hits.length, 'Expected shared file to refresh in '+lib.name)
  }
  await action('返回知识库')
  await ui.locator('nav button').nth(1).click()
  await ui.getByRole('button',{name:'文件列表',exact:true}).last().click()
  const count=context.pages().length
  await ui.locator('.browser tbody tr').filter({hasText:'笔记.md'}).dblclick()
  await visual.waitForFunction(()=>document.hasFocus(),null,{polling:150,timeout:8000})
  assert.equal(context.pages().length,count)
  await action('返回知识库')
  // Block only the atomic preferences write. Stop must still work; the next restart
  // has the same intended IDs as memory and must repair the stale file on disk.
  const blocked = join(profile,'preferences.json.new')
  await mkdir(blocked)
  try {
    await action('停止')
    await ui.locator('.toast').filter({hasText:'恢复记录保存失败'}).waitFor()
    await ui.getByRole('button',{name:'启动站点',exact:true}).waitFor()
    assert.deepEqual(await running(),libs.map(lib=>lib.id))
    assert.equal((await libInfo()).id,libs[0].id)
    await action('关闭提示')
  } finally { await rmdir(blocked) }
  await ui.locator('nav button').first().click()
  console.log('Visual save, shared library refresh and one-window-per-path passed')
  console.log('Office samples, private content filtering, image and line anchors passed')
  console.log('AI enabled live, model discovery, default selection and streaming passed')
  await action('重启')
  await ui.locator('.controls button:enabled').first().waitFor()
  assert.deepEqual(await running(),[libs[0].id])
  await action('停止')
  await ui.getByRole('button', {name:'启动站点',exact:true}).waitFor()
  assert.deepEqual(await running(),[])
  await mkdir(blocked)
  try {
    await action('启动站点')
    await ui.locator('.toast').filter({hasText:'恢复记录保存失败'}).waitFor()
    await ui.getByText('打开站点').waitFor()
    assert.equal((await libInfo()).id,libs[0].id)
    assert.deepEqual(await running(),[])
  } finally { await rmdir(blocked) }
  await action('重启')
  await ui.locator('.controls button:enabled').first().waitFor()
  assert.deepEqual(await running(),[libs[0].id])
  console.log('Running intent: failed writes do not block stop/start, same-state retries persist the latest intent')
  console.log('Desktop, reader, CSV, Mermaid, section jump, auto-refresh and lifecycle passed')
} finally {
  api.close()
  await browser?.close()
  await desktop?.close()
  if (processApp.exitCode === null && processApp.signalCode === null) {
    const exited = once(processApp,'exit')
    processApp.kill()
    await exited
  }
  await writeFile(settings,originalSettings)
  await writeFile(join(profile,'libraries.json'),originalLibraries)
}
