import { readFileSync, readdirSync } from 'node:fs'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { guides } from './inspect/guides.mjs'
import { callers } from './inspect/calls.mjs'
import { compare, handlers } from './inspect/host.mjs'

const groups = {
  editor: {host:'EditorWindow', scope:'Editor', skill:'editor'},
  manager: {host:'Program', scope:'Manager', skill:'ui'},
  site: {host:'Site', scope:'Reader', skill:'ui'}
}

// A few cross-file pointers for indirection that a string search misses. The
// bridge calls, receiving branches and all line numbers come from the working tree.
const related = {
  'editor.read': [['src/Files/MarkdownFile.cs', 'FileSnapshot Read(']],
  'editor.save': [
    ['src/Files/MarkdownFile.cs', 'FileSnapshot Save(', 'expected != version', 'Identity(current)'],
    ['tests/Files/Program.cs', 'Reject<FileConflictException>'], ['web/editor/smoke.mjs', 'mock.nextConflict=true'],
    ['scripts/desktop.mjs', '仍然覆盖']
  ],
  'editor.image': [['src/App/FileTools.cs', 'LoadImage('], ['src/Files/EditorImages.cs', 'string Read('], ['tests/Files/Program.cs', 'EditorImages.Read(']],
  'manager.files': [
    ['web/manager/FileBrowser.vue','function payload('],
    ['src/App/FileTools.cs','FilePageAsync(', 'LocalFiles.List(', 'const int pageSize'],
    ['web/manager/smoke.mjs', "click('下一页')"]
  ],
  'manager.cancelFiles': [
    ['src/App/FileTools.cs','fileScan?.Cancel()'], ['src/Files/LocalFiles.cs','cancellation.ThrowIfCancellationRequested()'],
    ['web/manager/smoke.mjs', "c.action==='cancelFiles'"]
  ],
  'manager.fileAction': [['src/App/FileTools.cs','FileActionAsync(']],
  'site.sheet': [['src/App/Site.cs', 'IResult SheetPage(']]
}

function read(file) {
  return readFileSync(new URL('../' + file, import.meta.url), 'utf8')
}

function pointers(key, warnings) {
  return (related[key] ?? []).map(([file, ...anchors]) => {
    let lines
    try { lines = read(file).split('\n') }
    catch (error) {
      if (error.code !== 'ENOENT') throw error
      warnings.push(`${key} 的关联提示已失效，找不到 ${file}`)
      return null
    }
    const positions = anchors.map(anchor => {
      const line = lines.findIndex(text => text.includes(anchor)) + 1
      if (!line) warnings.push(`${file} 未找到 ${anchor}，请检查 ${key} 的关联提示`)
      return line
    }).filter(Boolean)
    return file + (positions.length ? ':' + positions.join(',') : '')
  }).filter(Boolean)
}

export function inspect(group) {
  const {host} = groups[group]
  const path = `src/App/${host}.cs`
  const endpoints = handlers(group, path, read(path))
  const calls = [], dynamic = []
  const folder = `web/${group}/`
  for (const file of readdirSync(new URL('../' + folder, import.meta.url), {recursive:true}).sort()) {
    if (!/\.(vue|js)$/.test(file)) continue
    const name = folder + file.replaceAll('\\','/')
    const result = callers(name, read(name))
    calls.push(...result.calls)
    dynamic.push(...result.dynamic)
  }
  const {errors, warnings} = compare(calls, endpoints, dynamic)
  if (!endpoints.length || !calls.length) errors.push(`${group} 未识别到调用或注册，请检查提取规则`)
  for (const endpoint of endpoints) {
    endpoint.calls = calls.filter(c => c.name === endpoint.name && c.method === endpoint.method)
  }
  return {endpoints, warnings, errors}
}

function show(group, name, endpoints) {
  const {scope, skill, host} = groups[group]
  const files = group === 'editor' || (group === 'manager' && ['files','fileAction','cancelFiles'].includes(name))
  console.log(`web/${group}/ → src/App/${host}.cs · zhiyu-${skill} · ./scripts/test.ps1 -Scope ${scope}${files ? '（文件服务另测 Files）' : ''}`)
  if (!name) return console.log([...new Set(endpoints.map(e => `${group}.${e.name}`))].join('  '))
  if (!endpoints.some(e => e.name === name)) throw Error(`未知操作 ${group}.${name}，运行 npm run inspect -- ${group} 查看当前操作`)
  const paging = group === 'manager' && ['files','cancelFiles'].includes(name)
  const names = paging ? [name, name === 'files' ? 'cancelFiles' : 'files'] : [name]
  const warnings = []
  for (const endpoint of names.flatMap(n=>endpoints.filter(e=>e.name===n))) {
    console.log(`${endpoint.method ? endpoint.method + ' /api/' : group + '.'}${endpoint.name} → ${endpoint.at}`)
    for (const {at, fields} of endpoint.calls)
      console.log(`  调用 ${at}${fields?.length ? ' {' + fields.join(', ') + '}' : ''}`)
    if (!endpoint.calls.length) console.log('  未发现静态调用，检查动态分发或其他客户端')
    if (endpoint.fields?.length) console.log(`  处理端 GetProperty 读取 ${endpoint.fields.join(', ')}`)
    for (const ref of pointers(`${group}.${endpoint.name}`, warnings)) console.log(`  关联 ${ref}`)
  }
  if (paging) console.log('新请求和页面卸载都可取消扫描。Manager 用模拟消息验证，原生取消需另行验证。')
  diagnostics({warnings,errors:[]})
}

function diagnostics({warnings,errors}) {
  for (const message of warnings) console.warn(`提示 ${message}`)
  for (const message of errors) console.error(`错误 ${message}`)
  if (errors.length) process.exitCode = 1
}

function main(query) {
  const checking = query === '--check'
  const keys = Object.keys(groups)
  if (!query || query === '--help') {
    console.log('npm run inspect -- <editor|manager|site>[.操作名]  例如 editor.save、manager.files、site.sheet')
    console.log('从当前源码定位桥接和 HTTP 接口。… 表示字段需跟进变量或展开对象。npm run check 检查维护入口与静态调用。')
    return
  }
  const [key, name, extra] = query.split('.')
  if (!checking && (!keys.includes(key) || extra !== undefined || name === '')) throw Error('可查询 editor、manager、site，运行 npm run inspect 查看示例')
  if (checking) {
    const result = guides(fileURLToPath(new URL('../',import.meta.url)))
    console.log(`维护入口 · ${result.count} 项技能`)
    diagnostics(result)
  }
  for (const group of checking ? keys : [key]) {
    const {endpoints, errors, warnings} = inspect(group)
    if (checking) {
      console.log(`${group} · ${endpoints.length} 个处理入口`)
      for (const route of Object.keys(related).filter(r => r.startsWith(group + '.'))) {
        if (!endpoints.some(e => `${group}.${e.name}` === route)) warnings.push(`已找不到关联操作 ${route}`)
        pointers(route,warnings)
      }
    } else show(group, name, endpoints)
    const traced = name && endpoints.some(e=>e.name===name && e.calls.length)
    diagnostics({errors,warnings: traced ? [] : warnings})
  }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  try { main(process.argv[2]) }
  catch (error) { console.error(error.message); process.exitCode = 1 }
}
