import { createHash, randomUUID } from 'node:crypto'
import { constants, copyFileSync, lstatSync, mkdirSync, readFileSync, readdirSync, realpathSync, rmdirSync, rmSync, unlinkSync, writeFileSync } from 'node:fs'
import { basename, dirname, isAbsolute, join, relative, resolve, sep } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const project = realpathSync(fileURLToPath(new URL('..', import.meta.url)))
const idPattern = /^[a-f0-9]{32}$/
const diagnostic = /^(?:files|conflict|manager|reader|settings|ai|chat|workbook|word|visual)\.png$|^error\.log$/

// No paths from manifests are ever used as recursive deletion targets.
function checked(root, path) {
  const rel = relative(root, path)
  if (!rel || isAbsolute(rel) || rel.split(sep).includes('..')) throw Error(`越界路径 ${path}`)
  let current = root, info
  for (const part of rel.split(sep)) {
    current = join(current, part)
    info = lstatSync(current, {throwIfNoEntry:false})
    if (!info) return
    if (info.isSymbolicLink() || (!info.isDirectory() && !info.isFile()) || relative(current,realpathSync.native(current)))
      throw Error(`非普通路径 ${current}`)
  }
  return info
}

function files(root, path) {
  const info = checked(root,path)
  if (!info) return []
  if (info.isFile()) return [{path, size:info.size, mtime:info.mtimeMs}]
  return readdirSync(path).sort().flatMap(name => files(root,join(path,name)))
}

export function begin(root, owner) {
  if (!idPattern.test(owner)) throw Error('需要本轮运行标识')
  const folder = join(root,'artifacts','runs')
  checked(root,folder)
  mkdirSync(folder,{recursive:true})
  const run = join(folder,randomUUID().replaceAll('-',''))
  mkdirSync(run)
  writeFileSync(join(run,'active'),owner,{flag:'wx'})
  return run
}

function reportDigest(run, entries) {
  const hash = createHash('sha256')
  for (const {path} of entries) {
    if (!diagnostic.test(basename(path)) || dirname(path) !== run) throw Error(`非诊断文件 ${path}`)
    hash.update(basename(path)).update(createHash('sha256').update(readFileSync(path)).digest())
  }
  return hash.digest('hex')
}

// Only the script that allocated this fresh run may discard its temporary build
// and synthetic profile. An interrupted run stays protected, even in deep mode.
export function finish(root, run, success, owner) {
  const id = basename(run)
  if (!idPattern.test(id) || join(root,'artifacts','runs',id) !== run) throw Error('非本次运行目录')
  const active = join(run,'active')
  if (!checked(root,active)?.isFile() || readFileSync(active,'utf8') !== owner) throw Error('运行归属不符')
  const profile = join(run,'profile')
  for (const {path} of files(root,profile)) {
    if (dirname(path) === profile && diagnostic.test(basename(path)))
      copyFileSync(path,join(run,basename(path)),constants.COPYFILE_EXCL)
  }
  for (const part of ['build','profile']) {
    const dir = join(run,part)
    if (!checked(root,dir)) continue
    files(root,dir) // refuse links at any depth before a recursive removal
    rmSync(dir,{recursive:true,maxRetries:5,retryDelay:200})
  }
  const reports = files(root,run).filter(f=>f.path !== active)
  if (!reports.length && success) {
    unlinkSync(active)
    rmEmpty(run)
    return
  }
  const digest = reportDigest(run,reports)
  writeFileSync(join(run,'finished.json'),JSON.stringify({id,success,digest}),{flag:'wx'})
  unlinkSync(active)
  console.log(`诊断目录 ${run}`)
  clean(root,{apply:true,automatic:true})
}

function expired(root) {
  const folder = join(root,'artifacts','runs')
  if (!checked(root,folder)) return []
  const groups = {success:[],failure:[]}
  for (const id of readdirSync(folder)) {
    if (!idPattern.test(id)) continue
    const run = join(folder,id)
    try {
      const marker = join(run,'finished.json')
      if (checked(root,join(run,'active')) || !checked(root,marker)?.isFile()) continue
      const entries = files(root,run)
      const meta = JSON.parse(readFileSync(marker,'utf8'))
      const reports = entries.filter(f=>f.path !== marker)
      if (meta.id !== id || typeof meta.success !== 'boolean' || meta.digest !== reportDigest(run,reports))
        throw Error('记录已变动')
      groups[meta.success ? 'success' : 'failure'].push({run,entries,mtime:checked(root,marker).mtimeMs})
    } catch (e) { console.warn(`保留 ${id}，${e.message}`) }
  }
  const newest = (a,b) => b.mtime-a.mtime
  return [...groups.success.sort(newest).slice(1), ...groups.failure.sort(newest).slice(3)]
}

// Match only rebuildable outputs listed by MSBuild for that same project. Never
// delete an entire bin/obj tree, user documents, dependencies or release assets.
function compiled(root) {
  const result = new Map()
  for (const area of ['src','tests']) {
    const parent = join(root,area)
    if (!checked(root,parent)) continue
    for (const name of readdirSync(parent)) {
      const base = join(parent,name)
      if (!checked(root,base)?.isDirectory()) continue
      const projects = readdirSync(base).filter(n=>n.endsWith('.csproj'))
      if (!projects.length) continue
      for (const list of files(root,join(base,'obj'))) {
        if (!projects.some(p=>basename(list.path) === `${p}.FileListAbsolute.txt`)) continue
        for (const path of readFileSync(list.path,'utf8').split(/\r?\n/)) {
          if (!isAbsolute(path) || resolve(path)!==path) continue
          const rel = relative(base,path).replaceAll('\\','/')
          if (!/^(bin|obj)\/(Debug|Release)\/net[\w.-]+\/.+\.(dll|exe|pdb|cache|deps\.json|runtimeconfig\.json)$/i.test(rel)) continue
          const info = checked(root,path)
          if (info?.isFile() && info.mtimeMs <= list.mtime) result.set(path,{path,size:info.size,mtime:info.mtimeMs})
        }
      }
    }
  }
  return [...result.values()]
}

function rmEmpty(dir) {
  if (!readdirSync(dir).length) rmdirSync(dir)
}

export function clean(root,{apply=false,deep=false,automatic=false}={}) {
  const stale = expired(root)
  const cache = deep ? compiled(root) : []
  const entries = [...cache,...stale.flatMap(g=>g.entries)]
  const bytes = entries.reduce((n,f)=>n+f.size,0)
  if (!automatic) console.log(`${apply?'清理':'只读预览'} · 过期诊断 ${stale.length} 组 · 构建缓存 ${cache.length} 个 · 共 ${(bytes/1048576).toFixed(2)} MiB`)
  for (const group of stale) console.log(`  ${relative(root,group.run)}`)
  if (!apply) return bytes
  for (const f of entries) {
    const info = checked(root,f.path)
    if (!info?.isFile() || info.size !== f.size || info.mtimeMs !== f.mtime) throw Error(`文件已变动 ${f.path}`)
    unlinkSync(f.path)
  }
  for (const group of stale) rmEmpty(group.run)
  return bytes
}

if (process.argv[1] && pathToFileURL(process.argv[1]).href === import.meta.url) {
  const [mode,...args] = process.argv.slice(2)
  if (mode === 'begin') console.log(begin(project,args[0]))
  else if (mode === 'finish' && ['success','failure'].includes(args[1]) && idPattern.test(args[2])) finish(project,args[0],args[1] === 'success',args[2])
  else if (mode === 'clean' && args.every(option=>['--deep','--apply'].includes(option)))
    clean(project,{deep:args.includes('--deep'),apply:args.includes('--apply')})
  else throw Error('npm run clean -- [--deep] [--apply]')
}
