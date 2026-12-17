import test from 'node:test'
import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { chmodSync, copyFileSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

function fixture(t) {
  const cwd = mkdtempSync(join(tmpdir(),'zhiyu-index-'))
  t.after(()=>rmSync(cwd,{recursive:true,force:true}))
  const env = Object.fromEntries(Object.entries(process.env).filter(([key])=>!/^GIT_/i.test(key)))
  const git = (...args) => {
    const result = spawnSync('git',['-c','user.name=Test','-c','user.email=test@example.invalid','-c','commit.gpgsign=false',...args],{cwd,env,encoding:'utf8'})
    if (result.error) throw result.error
    return result
  }
  assert.equal(git('init','-q').status,0)
  assert.equal(git('config','--local','core.hooksPath','.githooks').status,0)
  for (const dir of ['.githooks','scripts','artifacts','docs']) mkdirSync(join(cwd,dir))
  for (const file of ['.gitignore','.githooks/pre-commit','scripts/repository.mjs'])
    copyFileSync(new URL('../'+file,import.meta.url),join(cwd,file))
  chmodSync(join(cwd,'.githooks/pre-commit'),0o755)
  return {git, put:(name,value)=>writeFileSync(join(cwd,name),value)}
}

test('normal staging ignores exports, and a forced addition fails the actual commit hook',t=>{
  const {git,put} = fixture(t)
  const paths = ['dsh-session-示例.zip','artifacts/临时.txt','ai.json','.env.local','model.onnx','private.pem']
  for (const name of paths) put(name,'DO_NOT_PRINT_FIXTURE')
  assert.equal(git('add','-A').status,0)
  const staged = git('ls-files','-z').stdout.split('\0')
  assert.ok(paths.every(name=>!staged.includes(name)))
  assert.equal(git('add','-f','--',...paths).status,0)
  put('ai.json','{}')
  const commit = git('commit','-qm','reject')
  assert.notEqual(commit.status,0)
  for (const name of paths) assert.ok(commit.stderr.includes(name),commit.stderr)
  assert.doesNotMatch(commit.stderr,/DO_NOT_PRINT_FIXTURE/)
})

test('real project resources can commit, large staged blob warns despite small working copy',t=>{
  const {git,put} = fixture(t)
  put('docs/示意图.png','image')
  put('docs/example.json','{}')
  put('docs/large.md',Buffer.alloc(5*1024*1024,65))
  assert.equal(git('add','-A').status,0)
  put('docs/large.md','small')
  const result = git('commit','-qm','allow')
  assert.equal(result.status,0,result.stderr)
  assert.match(result.stderr,/large\.md/)
  assert.match(result.stderr,/示意图/)
})
