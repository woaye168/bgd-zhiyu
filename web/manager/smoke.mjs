// In-memory WebView2 contract test. No native settings, network or installed models are used.
import { chromium } from 'playwright-core'
import { build } from 'vite'
import vue from '@vitejs/plugin-vue'
import assert from 'node:assert/strict'

const { output } = await build({ root:'web', configFile:false, plugins:[vue()], logLevel:'error',
  build:{write:false,rollupOptions:{input:'web/manager/index.html'}} })
const browser = await chromium.launch({ channel:'msedge' })
try {
  const page = await browser.newPage({viewport:{width:860,height:600}})
  const errors = []
  page.on('pageerror', e => errors.push(e.message))
  page.setDefaultTimeout(5000)
  await page.route('**/*', route => {
    const path = new URL(route.request().url()).pathname.slice(1)
    const item = output.find(f => f.fileName === path)
    if (!item) return route.fulfill({status:404})
    const contentType = {html:'text/html',js:'text/javascript',css:'text/css'}[path.split('.').pop()]
    return route.fulfill({contentType,body:item.code ?? item.source})
  })
  await page.addInitScript(() => {
    let listener
    const data = window.mock = {
      config:{baseUrl:'https://example.org/v1',hasKey:false,models:[],defaultModel:'',embeddingDir:'',rerankerDir:''},
      list:{version:'1.0.0',libraries:['设计资料','游戏配置'].map((name,i) => ({id:String(i+1),name,sources:[],running:true,ai:false,urls:['http://127.0.0.1:31001/']}))},
      progress:{busy:false}, update:{state:'checking',message:'正在检查'}, calls:[]
    }
    window.chrome.webview = {
      addEventListener(type,fn) {listener=fn},
      postMessage({id,action,data:payload}) {
        // The WebView2 boundary serializes even nested Vue reactive arrays to JSON.
        payload = JSON.parse(JSON.stringify(payload))
        data.calls.push({action,payload})
        let result
        switch(action) {
          case 'list': result=data.list; break
          case 'aiGet': result=data.config; break
          case 'aiModels': result=['first','second']; break
          case 'aiSave':
            data.config={...payload,hasKey:true}
            for(const lib of data.list.libraries) lib.ai=payload.enabledIds.includes(lib.id)
            break
          case 'save': data.list.libraries.find(l=>l.id===payload.id).ai=payload.ai; break
          case 'pick': result='D:/model'; break
          case 'modelDownload': data.progress={busy:true,kind:payload.kind,percent:40,status:'下载中'}; break
          case 'modelCancel': data.progress={busy:false,kind:data.progress.kind,status:'已取消'}; break
          case 'modelProgress': result=data.progress; break
          case 'updateStatus': result=data.update; break
          case 'update': data.update={state:'available',message:'可升级',version:'v1.1.0'}; break
          case 'installUpdate': data.update={state:'downloading',message:'正在下载 12%'}; break
        }
        queueMicrotask(()=>listener({data:{id,result:structuredClone(result)}}))
      }
    }
  })
  const button = name => page.getByRole('button',{name,exact:true})
  const click = name => button(name).click()
  await page.goto('https://zhiyu.invalid/manager/index.html')
  await page.waitForFunction(()=>mock.calls.some(c=>c.action==='updateStatus'))
  await page.evaluate(()=>mock.update={state:'latest',message:'已是最新版本'})
  await click('AI 配置')
  const enabled = page.locator('.library-grid input')
  assert.equal(await enabled.first().isChecked(),true)
  await page.getByLabel('API Key').fill('test')
  await click('刷新模型')
  await page.locator('select').selectOption('second')
  await click('手动输入')
  await page.locator('#model-id').fill('my-model')
  await click('选择向量模型目录')
  await click('下载重排模型')
  await page.getByText('40%').waitFor()
  await click('取消下载')
  await page.getByText('已取消').waitFor()
  await click('下载重排模型')
  await page.evaluate(()=>Object.assign(mock.progress,{busy:false,status:'完成',path:'D:/downloaded'}))
  await page.getByText('目录已填入，请保存配置。').waitFor()
  await enabled.first().uncheck()
  await click('保存配置')
  await click('启用 AI')
  await click('打开本机链接')
  const config = await page.evaluate(()=>mock.config)
  assert.equal(config.defaultModel,'my-model')
  assert.equal(config.embeddingDir,'D:/model')
  assert.equal(config.rerankerDir,'D:/downloaded')
  assert.deepEqual(config.models,['my-model','first','second'])
  assert.equal(await page.evaluate(()=>mock.calls.find(c=>c.action==='open').payload.url),'http://127.0.0.1:31001/')
  assert.equal(await page.evaluate(()=>mock.calls.filter(c=>c.action==='update').length),0)
  assert.equal(await page.evaluate(()=>mock.calls.filter(c=>c.action==='updateStatus').length),2)
  await click('AI 配置')
  assert.equal(await page.locator('[type=password]').inputValue(),'')
  assert.equal(await page.locator('.library-grid input').first().isChecked(),true)
  await click('清空模型列表')
  assert.equal(await page.locator('#model-id').inputValue(),'')
  await click('取消')
  await click('应用设置')
  await click('检查更新')
  assert.equal(await page.evaluate(()=>mock.calls.some(c=>c.action==='installUpdate')),false)
  await click('发现新版本 v1.1.0')
  await page.locator('.versions').getByText('正在下载 12%').waitFor()
  await page.evaluate(()=>mock.update.message='正在下载 75%')
  await page.locator('.versions').getByText('正在下载 75%').waitFor()
  assert.equal(await page.evaluate(()=>mock.calls.filter(c=>c.action==='installUpdate').length),1)
  await page.evaluate(()=>mock.update={state:'error',message:'下载失败，请重试'})
  await page.locator('.toast').getByText('下载失败，请重试').waitFor()
  assert.equal(await button('检查更新').isEnabled(),true)
  assert.deepEqual(errors,[])
  console.log('AI settings, model download, library enablement, local link and one-click update passed')
} finally { await browser.close() }
