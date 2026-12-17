import test from 'node:test'
import assert from 'node:assert/strict'
import { existsSync, mkdirSync, mkdtempSync, readdirSync, realpathSync, rmSync, symlinkSync, utimesSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { begin as allocate, clean, finish as complete } from './artifacts.mjs'

const owner = 'a'.repeat(32)
const begin = root => allocate(root,owner)
const finish = (root,run,success) => complete(root,run,success,owner)

function fixture(t) {
  const root = realpathSync(mkdtempSync(join(tmpdir(),'zhiyu-clean-')))
  t.after(()=>rmSync(root,{recursive:true,force:true}))
  return root
}

function sample(root, success) {
  const run = begin(root)
  mkdirSync(join(run,'build'))
  mkdirSync(join(run,'profile'))
  writeFileSync(join(run,'build','Zhiyu.exe'),'temporary')
  writeFileSync(join(run,'profile','libraries.json'),'private')
  writeFileSync(join(run,'profile',success?'visual.png':'error.log'),'report')
  finish(root,run,success)
  return run
}

test('discard isolated runtime, retain latest screenshots and three failures', t=>{
  const root = fixture(t)
  const ok = sample(root,true)
  assert.deepEqual(readdirSync(ok).sort(),['finished.json','visual.png'])
  utimesSync(join(ok,'finished.json'),1,1)
  sample(root,true)
  assert.equal(existsSync(ok),false)
  const failed = sample(root,false)
  utimesSync(join(failed,'finished.json'),1,1)
  for (let i=0;i<3;i++) sample(root,false)
  assert.equal(existsSync(failed),false)
  assert.equal(readdirSync(join(root,'artifacts','runs')).length,4)
})

test('protect historical, active, unknown and manually changed folders', t=>{
  const root = fixture(t)
  const active = begin(root)
  assert.throws(()=>complete(root,active,true,'b'.repeat(32)),/归属/)
  const legacy = join(root,'artifacts','desktop-'+'c'.repeat(32))
  mkdirSync(legacy)
  const edited = sample(root,true)
  writeFileSync(join(edited,'visual.png'),'manual')
  sample(root,true)
  clean(root,{apply:true,deep:true})
  assert.ok([legacy,active,edited].every(path=>existsSync(path)))
  assert.throws(()=>finish(root,legacy,true))
  assert.throws(()=>finish(root,edited,true))
})

test('links in managed trees and linked parent folders fail closed', t=>{
  const root = fixture(t), run = begin(root), data = join(root,'user')
  mkdirSync(data)
  writeFileSync(join(data,'original.md'),'protected')
  mkdirSync(join(run,'profile'))
  symlinkSync(data,join(run,'profile','linked'),'junction')
  assert.throws(()=>finish(root,run,true),/非普通路径/)
  const other = fixture(t)
  symlinkSync(data,join(other,'artifacts'),'junction')
  assert.throws(()=>begin(other),/非普通路径/)
  assert.throws(()=>clean(other,{apply:true}),/非普通路径/)
  assert.deepEqual(readdirSync(data),['original.md'])
})

test('deep preview and apply only consider known local MSBuild outputs', t=>{
  const root = fixture(t), base = join(root,'src','App')
  const obj = join(base,'obj'), bin = join(base,'bin','Release','net10.0')
  mkdirSync(obj,{recursive:true}); mkdirSync(bin,{recursive:true})
  writeFileSync(join(base,'App.csproj'),'')
  const all = [join(bin,'App.dll'),join(bin,'user.md'),join(root,'user.dll'),join(bin,'edited.dll')]
  for (const path of all) writeFileSync(path,'data')
  writeFileSync(join(obj,'App.csproj.FileListAbsolute.txt'),all.join('\r\n'))
  utimesSync(all[3],new Date(),new Date(Date.now()+60000))
  assert.equal(clean(root,{apply:true}),0)
  assert.equal(clean(root,{deep:true}),4)
  assert.ok(existsSync(all[0]))
  clean(root,{apply:true,deep:true})
  assert.equal(existsSync(all[0]),false)
  assert.ok(all.slice(1).every(f=>existsSync(f)))
})
