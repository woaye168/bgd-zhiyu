import { chromium } from 'playwright-core'
import { spawn } from 'node:child_process'
import { join } from 'node:path'
import { mkdir, readFile, writeFile } from 'node:fs/promises'
import { setTimeout as delay } from 'node:timers/promises'
import assert from 'node:assert/strict'

assert.equal(process.env.GITHUB_ACTIONS,'true','Use a fresh Windows Actions runner')
const app = join(process.env.LOCALAPPDATA,'Programs','BGD-Zhiyu','Zhiyu.exe')
const profile = join(process.env.LOCALAPPDATA,'BGD','Zhiyu')
const config = join(profile,'libraries.json')
const fixture = JSON.stringify([{id:'6a369b0bf910442499062be2ed80bbfa',name:'迁移测试',port:31333,ai:false}])
await mkdir(profile,{recursive:true})
await writeFile(config,fixture,{flag:'wx'})
const proc = spawn(app,[],{stdio:'inherit',env:{...process.env,
  WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS:'--remote-debugging-port=0'}})
proc.unref()
async function connect(version,timeout) {
  let lastError
  const end = Date.now()+timeout
  while (Date.now()<end) {
    let browser
    try {
      const file=join(profile,'WebView','EBWebView','DevToolsActivePort')
      const port=Number((await readFile(file,'utf8')).split('\n')[0])
      browser=await chromium.connectOverCDP(`http://127.0.0.1:${port}`,{timeout:2500})
      const page=browser.contexts()[0].pages()[0]
      await page.getByText('迁移测试',{exact:true}).first().waitFor({timeout:5000})
      const text=await page.locator('aside').innerText()
      if (!text.includes(version)) throw new Error(text)
      console.log('Running:',text)
      return {browser,page}
    } catch(e) {lastError=e; await browser?.close(); await delay(900)}
  }
  throw lastError
}
const old=await connect('0.2.0',60000)
const upgrade=old.page.locator('.upgrade')
await upgrade.waitFor({timeout:45000})
const version=(await upgrade.innerText()).match(/\d+\.\d+\.\d+/)[0]
await upgrade.click()
await old.browser.close()
const deadline=Date.now()+180000
while(proc.exitCode===null && Date.now()<deadline) await delay(500)
assert.equal(proc.exitCode,0)
const next=await connect(version,120000)
assert.equal(await readFile(config,'utf8'),fixture)
await next.browser.close()
console.log(`Upgrade to ${version} and configuration retention verified`)
