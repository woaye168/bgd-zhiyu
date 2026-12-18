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
      list:{version:'1.0.0',preferences:{closeToTray:false,login:'off',restoreSites:false},libraries:['设计资料','游戏配置'].map((name,i) => ({
        id:String(i+1), name, sources:i===0?[]:[{id:'a',name:'开发',path:'D:/docs',enabled:true},{id:'b',name:'配置',path:'D:/table.xlsx',enabled:true}], running:i===0, ai:false, lan:false, port:31001+i,
        autoPort:i===0, autoRefresh:true, aiSummary:'星澜已就绪',aiStatus:'索引状态详情',preferredAdapter:'', urls:[`http://127.0.0.1:${31001+i}/`],
        adapters:[{id:'a',name:'以太网',address:'10.0.0.1'},{id:'b',name:'Wi-Fi',address:'10.0.0.2'}]
      }))},
      progress:{busy:false}, update:{state:'checking',message:'正在检查'}, calls:[]
    }
    window.chrome.webview = {
      addEventListener(type,fn) {listener=fn},
      postMessage({id,action,data:payload}) {
        // The WebView2 boundary serializes even nested Vue reactive arrays to JSON.
        payload = JSON.parse(JSON.stringify(payload))
        data.calls.push({action,payload})
        let result, error
        switch(action) {
          case 'list': result=data.list; break
          case 'preference':
            if (data.failPreference) error='模拟应用设置保存失败'
            else data.list.preferences[payload.field]=payload.value
            break
          case 'files': {
            const single = payload.sourceId==='b'
            const files = single ? ['table.xlsx'] : ['版本.md','世界观/版本说明.TXT','开发.docx','设计.csv','材料.xlsx','图片.png',...(data.extraFiles||[])]
            const prefix = payload.path ? payload.path+'/' : ''
            const entries = files.filter(path=>path.startsWith(prefix)).flatMap((path,i)=>{
              const name = path.split('/').pop()
              if (payload.query && !name.includes(payload.query)) return []
              if (!payload.query && path.slice(prefix.length).includes('/')) return [{name:'世界观',path:'世界观',folder:true}]
              return [{name,path,folder:false,size:1024*(i+1),modified:`2026-12-0${i+1}T08:00:00Z`,plugin:name.endsWith('.md')?'内置编辑器':''}]
            })
            const filtered=entries.filter(e=>e.folder || (/\.(md|txt|docx|xlsx|csv)$/i.test(e.name)&&(!payload.filter||e.name.toLowerCase().endsWith('.'+payload.filter))))
            filtered.sort((a,b)=>a.folder!==b.folder ? (a.folder?-1:1) :
              (payload.reverse?-1:1)*(payload.sort==='size'?a.size-b.size:payload.sort==='modified'?a.modified.localeCompare(b.modified):a.name.localeCompare(b.name,'zh-CN',{numeric:true})))
            const page=Math.min(payload.page,Math.max(0,Math.ceil(filtered.length/50)-1))
            result={entries:filtered.slice(page*50,page*50+50),total:filtered.length,page,pageSize:50,single}; break
          }
          case 'cancelFiles': break
          case 'fileAction':
            if(payload.verb==='read') data.list.libraries.find(lib=>lib.id===payload.id).running=true
            break
          case 'dirty': break
          case 'aiGet': result=data.config; break
          case 'aiModels': result=['first','second']; break
          case 'aiProbe':
            if (payload.defaultModel==='first') error='不支持工具调用'
            else result='模型工具调用验证成功'
            break
          case 'aiSave':
            data.config={...payload,hasKey:true}
            for(const lib of data.list.libraries) lib.ai=payload.enabledIds.includes(lib.id)
            break
          case 'save': {
            const original = data.list.libraries.find(l=>l.id===payload.id)
            if (original) Object.assign(original,payload,{autoPort:!payload.port,port:payload.port||original.port})
            else data.list.libraries.push({...payload,id:'3',urls:[],adapters:[]})
            result = original?.id || '3'
            break
          }
          case 'toggle': {
            const library = data.list.libraries.find(l=>l.id===payload.id)
            if (data.failNextToggle) {error='模拟保存失败'; data.failNextToggle=false; break}
            library[payload.field] = payload.value
            const lan = library.adapters.map(a=>`http://${a.address}:${library.port}/`)
            if (library.preferredAdapter==='b') lan.reverse()
            library.urls = [library.urls[0], ...library.lan ? lan : []]
            library.networkStatus = library.lan ? '局域网可用' : ''
            break
          }
          case 'pick': result='D:/model'; break
          case 'modelDownload': data.progress={busy:true,kind:payload.kind,percent:40,status:'下载中',downloaded:800000000,total:2000000000,speed:12000000}; break
          case 'modelCancel': data.progress={busy:false,kind:data.progress.kind,status:'已取消'}; break
          case 'modelProgress': result=data.progress; break
          case 'updateStatus': result=data.update; break
          case 'update': data.update={state:'available',message:'可升级',version:'v1.1.0'}; break
          case 'installUpdate': data.update={state:'downloading',message:'正在下载 12%'}; break
        }
        const respond=()=>listener({data:{id,error,result:structuredClone(result)}})
        if(action==='files' && data.pauseList) window.finishList=respond
        else queueMicrotask(respond)
      }
    }
  })
  const button = name => page.getByRole('button',{name,exact:true})
  const click = name => button(name).click()
  await page.goto('https://zhiyu.invalid/manager/index.html')
  await page.waitForFunction(()=>mock.calls.some(c=>c.action==='updateStatus'))
  await page.getByRole('switch',{name:'自动刷新'}).waitFor()
  assert.equal(await page.locator('.brand').textContent(),'知屿')
  assert.equal(await button('AI 配置').count(),0)
  assert.equal(await page.locator('.ai-overview').count(),0)
  assert.match(await button('应用设置').textContent(),/v1.0.0/)
  await page.evaluate(()=>mock.update={state:'latest',message:'已是最新版本'})
  const toggle = name => page.getByRole('switch',{name,exact:true})
  assert.equal(await page.getByRole('switch').count(),3)
  await click('局域网设置')
  assert.equal(await toggle('允许局域网使用星澜').isChecked(),true)
  await toggle('允许局域网使用星澜').uncheck()
  await page.keyboard.press('Escape')
  await toggle('局域网访问').check()
  await page.getByText('局域网可用').waitFor()
  assert.equal(await page.locator('.toggle-group').evaluate(el=>el.scrollWidth<=el.clientWidth),true)
  assert.deepEqual(await page.locator('.toggle-group label').evaluateAll(items=>items.map(item=>getComputedStyle(item).borderTopWidth)),['0px','0px','0px'])
  const addresses = page.locator('.address code')
  assert.equal(await addresses.count(),2)
  await click('其他局域网地址（1）')
  assert.equal(await addresses.count(),3)
  await click('收起其他地址')
  await click('访问设置')
  await page.getByLabel('首选网卡').selectOption('b')
  assert.equal(await addresses.nth(1).textContent(),'http://10.0.0.2:31001/')
  await toggle('自动刷新').uncheck()
  await click('编辑')
  assert.equal(await page.locator('dialog[open] .toggle-group').count(),0)
  assert.equal(await page.getByLabel('端口').inputValue(),'')
  await click('保存更改')
  const saved = await page.evaluate(()=>mock.calls.find(c=>c.action==='save').payload)
  assert.equal(saved.port,0)
  assert.equal('autoPort' in saved,false)
  await click('关闭提示')
  assert.match(await page.locator('.summary').textContent(),/端口 31001/)
  assert.equal(await toggle('自动刷新').isChecked(),false)
  assert.equal(await toggle('局域网访问').isChecked(),true)
  await click('局域网设置')
  assert.equal(await toggle('允许局域网使用星澜').isChecked(),false)
  await click('访问设置')
  assert.equal(await page.getByLabel('首选网卡').inputValue(),'b')
  await page.keyboard.press('Escape')
  await click('应用设置')
  const close = page.getByLabel('关闭主窗口时',{exact:true})
  const login = page.getByLabel('登录 Windows 时',{exact:true})
  const restore = toggle('启动知屿时恢复上次运行的站点')
  async function checkMainPane() {
    assert.ok(await page.locator('main').evaluate(el=>el.scrollWidth<=el.clientWidth &&
      document.documentElement.scrollWidth<=innerWidth && (el.scrollHeight<=el.clientHeight ||
        ['auto','scroll'].includes(getComputedStyle(el).overflowY))), '主区不应横向溢出，内容超高时应允许用户滚动')
  }
  async function checkSettingsLayout() {
    await checkMainPane()
    const sidebar = await page.locator('aside').boundingBox()
    const main = page.locator('main')
    assert.ok(await main.locator('.setting').evaluateAll(rows=>{
      const separate = boxes => boxes.every((a,i)=>boxes.slice(0,i).every(b=>
        a.left>=b.right || a.right<=b.left || a.top>=b.bottom || a.bottom<=b.top))
      const bounds = rows.map(row=>row.getBoundingClientRect())
      return separate(bounds) && rows.every((row,i)=>{
        const children = [...row.children].map(child=>child.getBoundingClientRect())
        return separate(children) && children.every(r=>r.width && r.height && r.top>=bounds[i].top &&
          r.bottom<=bounds[i].bottom && r.left>=bounds[i].left && r.right<=bounds[i].right)
      })
    }), '设置项图标、说明和控件应完整显示且互不重叠')
    assert.ok(await main.locator('.setting .grow, .setting small').evaluateAll(items=>
      items.every(el=>el.clientHeight && el.scrollWidth<=el.clientWidth && el.scrollHeight<=el.clientHeight)), '设置文案不应截断')
    // A short page may already fit. Otherwise its last action must be reachable in the main pane.
    await button('GitHub').click({trial:true})
    assert.deepEqual(await page.locator('aside').boundingBox(),sidebar)
    await button('应用设置').click({trial:true})
    for (const control of [close,login,restore]) await control.click({trial:true})
  }
  assert.equal(await close.inputValue(),'false')
  assert.equal(await login.inputValue(),'off')
  assert.equal(await restore.isChecked(),false)
  await close.selectOption({label:'最小化到系统托盘'})
  await page.getByText('关闭主窗口后，站点将继续在后台运行。').waitFor()
  await login.selectOption({label:'启动知屿'})
  await login.selectOption({label:'在后台启动知屿'})
  await restore.check()
  assert.equal(await page.locator('.startup .setting').count(),3)
  await checkSettingsLayout()
  assert.deepEqual(await page.evaluate(()=>mock.calls.filter(c=>c.action==='preference').map(c=>c.payload)),[
    {field:'closeToTray',value:true}, {field:'login',value:'window'}, {field:'login',value:'background'}, {field:'restoreSites',value:true}
  ])
  assert.equal(await page.locator('.toast').count(),0)
  await page.evaluate(()=>mock.failPreference=true)
  await login.selectOption('off')
  await page.getByText('模拟应用设置保存失败').waitFor()
  assert.equal(await login.inputValue(),'background')
  await restore.click()
  assert.equal(await restore.isChecked(),true)
  await page.evaluate(()=>mock.failPreference=false)
  await click('关闭提示')
  await click('GitHub')
  await click('AGPL-3.0')
  assert.equal(await page.evaluate(()=>mock.calls.some(c=>c.action==='repository')),true)
  assert.equal(await page.evaluate(()=>mock.calls.some(c=>c.action==='license')),true)
  await click('AI 配置')
  assert.equal(await page.locator('dialog[open]').count(),0)
  const enabled = page.locator('.library-grid input')
  assert.equal(await enabled.first().isChecked(),false)
  await click('全选')
  assert.equal(await enabled.first().isChecked(),true)
  assert.equal(await enabled.last().isChecked(),true)
  await click('取消全选')
  assert.equal(await enabled.last().isChecked(),false)
  await enabled.last().check()
  await click('反选')
  assert.equal(await enabled.first().isChecked(),true)
  assert.equal(await enabled.last().isChecked(),false)
  await enabled.first().uncheck()
  assert.equal(await page.evaluate(()=>window.zhiyuDirty),false)
  await page.getByLabel('API Key').fill('test')
  assert.equal(await page.evaluate(()=>window.zhiyuDirty),true)
  assert.deepEqual(await page.evaluate(()=>mock.calls.findLast(c=>c.action==='dirty').payload),{value:true})
  await click('刷新模型')
  await click('测试')
  await page.getByText('不支持工具调用').waitFor()
  const model=page.locator('#model-id')
  await model.fill('sec')
  await page.getByRole('option',{name:'second'}).click()
  assert.equal(await model.inputValue(),'second')
  assert.equal(await page.locator('.probe-feedback').count(),0)
  await model.fill('fir')
  await model.press('ArrowDown')
  await model.press('Enter')
  assert.equal(await model.inputValue(),'first')
  await model.fill('my-model')
  await click('测试')
  await page.getByText('模型工具调用验证成功').waitFor()
  await click('选择向量模型目录')
  await click('下载重排模型')
  await page.getByText('40%').waitFor()
  await page.getByText('800 MB / 2 GB').waitFor()
  await page.getByText('12 MB/s').waitFor()
  assert.equal(await page.locator('.ai-editor').evaluate(el=>el.scrollWidth<=el.clientWidth),true)
  await click('取消下载')
  await page.getByText('已取消').waitFor()
  await click('下载重排模型')
  await page.evaluate(()=>Object.assign(mock.progress,{busy:false,status:'完成',path:'D:/downloaded'}))
  await page.getByText('完成',{exact:true}).waitFor()
  assert.equal(await page.locator('#reranker').inputValue(),'D:/downloaded')
  await click('保存配置')
  await button('AI 配置').waitFor()
  assert.equal(await page.evaluate(()=>window.zhiyuDirty),false)
  await click('设计资料')
  await toggle('AI 问答').check()
  await page.getByText('星澜已就绪').waitFor()
  assert.equal(await page.locator('.ai-overview').getAttribute('title'),'索引状态详情')
  await click('打开站点')
  const config = await page.evaluate(()=>mock.config)
  assert.equal(config.defaultModel,'my-model')
  assert.equal(config.embeddingDir,'D:/model')
  assert.equal(config.rerankerDir,'D:/downloaded')
  assert.deepEqual(config.models,['my-model','first','second'])
  assert.equal(await page.evaluate(()=>mock.calls.find(c=>c.action==='open').payload.id),'1')
  assert.equal(await page.evaluate(()=>mock.calls.filter(c=>c.action==='update').length),0)
  assert.equal(await page.evaluate(()=>mock.calls.filter(c=>c.action==='updateStatus').length),2)
  await page.setViewportSize({width:1100,height:750})
  await click('应用设置')
  assert.equal(await close.inputValue(),'true')
  assert.equal(await login.inputValue(),'background')
  assert.equal(await restore.isChecked(),true)
  await checkSettingsLayout()
  await page.setViewportSize({width:1100,height:1080})
  await checkSettingsLayout()
  await page.setViewportSize({width:1100,height:750})
  await click('AI 配置')
  assert.equal(await page.locator('[type=password]').inputValue(),'')
  assert.equal(await page.locator('.library-grid input').first().isChecked(),true)
  await checkMainPane()
  await click('密钥选项')
  await click('清除已存密钥')
  assert.equal(await page.locator('[type=password]').isDisabled(),true)
  await click('密钥选项')
  await click('撤销清除')
  await click('下载向量模型')
  await page.getByText('40%').waitFor()
  await page.evaluate(()=>Object.assign(mock.progress,{busy:false,status:'已自动应用',path:'D:/vectors'}))
  await page.getByText('已自动应用',{exact:true}).waitFor()
  assert.equal(await page.locator('#embedding').inputValue(),'D:/vectors')
  assert.equal(await page.evaluate(()=>window.zhiyuDirty),false)
  await click('返回应用设置')
  await click('AI 配置')
  await click('清空模型列表')
  assert.equal(await page.locator('#model-id').inputValue(),'')
  await click('返回应用设置')
  await click('继续编辑')
  assert.equal(await page.locator('#model-id').inputValue(),'')
  await click('游戏配置')
  await click('放弃更改')
  await page.getByRole('heading',{name:'游戏配置'}).waitFor()
  assert.equal(await page.evaluate(()=>window.zhiyuDirty),false)
  assert.deepEqual(await page.evaluate(()=>mock.calls.findLast(c=>c.action==='dirty').payload),{value:false})
  await click('编辑')
  assert.equal(await page.getByLabel('端口').inputValue(),'31002')
  await click('取消')
  await button('启动站点').waitFor()
  await button('打开文件夹').first().click()
  await page.evaluate(()=>mock.pauseList=true)
  await button('文件列表').first().click()
  await page.getByText('正在读取…',{exact:true}).waitFor()
  await click('返回知识库')
  await page.evaluate(()=>{ mock.pauseList=false; window.finishList() })
  assert.equal(await page.evaluate(()=>mock.calls.some(c=>c.action==='cancelFiles')),true)
  await button('启动站点').waitFor()
  await button('文件列表').first().click()
  const files=page.getByRole('table',{name:'文件列表'})
  const file = name=>files.getByText(name,{exact:true})
  await file('版本.md').waitFor()
  assert.equal(await files.locator('tbody tr').count(),5)
  assert.equal(await file('图片.png').count(),0)
  await file('世界观').click({button:'right'})
  assert.equal(await page.getByRole('menuitem').count(),1)
  await page.keyboard.press('Escape')
  await click('大小')
  assert.match(await files.locator('tbody tr').nth(1).innerText(),/材料.xlsx/)
  await click('修改时间')
  await click('修改时间')
  assert.match(await files.locator('tbody tr').nth(1).innerText(),/版本.md/)
  await page.getByLabel('筛选文件类型').selectOption('docx')
  assert.equal(await files.locator('tbody tr').count(),2)
  await file('开发.docx').dblclick()
  await page.getByLabel('筛选文件类型').selectOption('')
  await file('世界观').dblclick()
  await file('版本说明.TXT').waitFor()
  await click('开发')
  const query = page.getByLabel('搜索文件名')
  await query.fill('版本')
  await file('版本说明.TXT').waitFor()
  assert.equal(await files.locator('tbody tr').count(),2)
  await query.fill('')
  await file('版本.md').dblclick()
  await file('版本.md').click({button:'right'})
  assert.equal(await page.getByRole('menuitem').count(),6)
  await page.getByRole('menuitem',{name:'用内置编辑器打开'}).click()
  for (const name of ['打开方式…','复制绝对路径','在资源管理器中定位','使用系统默认程序打开','在站点阅读']) {
    await click('版本.md 的操作')
    await page.getByRole('menuitem',{name}).click()
  }
  await page.evaluate(()=>mock.extraFiles=['配置新表.csv'])
  await file('配置新表.csv').waitFor({timeout:6500})
  await page.evaluate(()=>mock.extraFiles=Array.from({length:115},(_,i)=>`批次${i}.md`))
  await click('刷新文件列表')
  await button('下一页').waitFor()
  assert.equal(await files.locator('tbody tr').count(),50)
  await click('下一页')
  await page.getByText('2 / 3',{exact:true}).waitFor()
  await query.fill('批次114')
  await file('批次114.md').waitFor()
  assert.equal(await files.locator('tbody tr').count(),1)
  await click('返回知识库')
  await button('打开站点').waitFor()
  await button('文件列表').last().click()
  await file('table.xlsx').dblclick()
  await click('返回知识库')
  const actions = await page.evaluate(()=>mock.calls.filter(c=>c.action==='fileAction').map(c=>c.payload))
  assert.deepEqual(actions.map(a=>a.verb),['folder','auto','auto','plugin','choose','copy','reveal','default','read','auto'])
  assert.deepEqual(actions[0],{id:'2',sourceId:'a',path:'',verb:'folder'})
  assert.deepEqual(actions.at(-1),{id:'2',sourceId:'b',path:'',verb:'auto'})
  await click('新建知识库')
  await page.getByLabel('知识库名称').fill('新资料')
  await click('创建知识库')
  await page.getByRole('heading',{name:'新资料'}).waitFor()
  assert.equal(await toggle('自动刷新').isChecked(),true)
  assert.equal(await toggle('局域网访问').isChecked(),false)
  assert.equal(await toggle('AI 问答').isChecked(),true)
  assert.equal(await page.evaluate(()=>mock.list.libraries.at(-1).lanAi),true)
  assert.deepEqual(await page.evaluate(()=>mock.calls.filter(c=>c.action==='toggle').map(c=>c.payload)),[
    {id:'1',field:'lanAi',value:false},
    {id:'1',field:'lan',value:true}, {id:'1',field:'preferredAdapter',value:'b'},
    {id:'1',field:'autoRefresh',value:false}, {id:'1',field:'ai',value:true}
  ])
  await page.evaluate(()=>mock.failNextToggle=true)
  await toggle('AI 问答').click()
  await page.getByText('模拟保存失败').waitFor()
  assert.equal(await toggle('AI 问答').isChecked(),true)
  await page.setViewportSize({width:1100,height:750})
  await click('应用设置')
  await click('检查更新')
  assert.equal(await page.evaluate(()=>mock.calls.some(c=>c.action==='installUpdate')),false)
  await click('发现新版本 v1.1.0')
  await page.locator('.versions').getByText('正在下载 12%').waitFor()
  await page.evaluate(()=>mock.update.message='正在下载 75%')
  await page.locator('.versions').getByText('正在下载 75%').waitFor()
  assert.equal(await page.evaluate(()=>mock.calls.filter(c=>c.action==='installUpdate').length),1)
  // Cancelling the final exit prompt restores the same offer without another version check.
  await page.evaluate(()=>mock.update={state:'available',message:'可升级',version:'v1.1.0'})
  await click('发现新版本 v1.1.0')
  await page.locator('.versions').getByText('正在下载 12%').waitFor()
  assert.equal(await page.evaluate(()=>mock.calls.filter(c=>c.action==='installUpdate').length),2)
  await page.evaluate(()=>mock.update={state:'error',message:'下载失败，请重试'})
  await page.locator('.toast').getByText('下载失败，请重试').waitFor()
  assert.equal(await button('检查更新').isEnabled(),true)
  assert.deepEqual(errors,[])
  console.log('Manager checks passed: startup preferences, automatic ports, LAN AI, five formats, source browsing, file actions, search, refresh, adapters, AI settings, updates')
} finally { await browser.close() }
