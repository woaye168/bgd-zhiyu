import test from 'node:test'
import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { chmodSync, copyFileSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

function fixture(t, enabled=true) {
  const cwd = mkdtempSync(join(tmpdir(),'zhiyu-index-'))
  t.after(()=>rmSync(cwd,{recursive:true,force:true}))
  const env = Object.fromEntries(Object.entries(process.env).filter(([key])=>!/^GIT_/i.test(key)))
  env.GIT_CONFIG_GLOBAL = join(cwd,'.git','test-global')
  env.GIT_CONFIG_NOSYSTEM = '1'
  const git = (...args) => {
    const result = spawnSync('git',['-c','user.name=Test','-c','user.email=test@example.invalid','-c','commit.gpgsign=false',...args],{cwd,env,encoding:'utf8'})
    if (result.error) throw result.error
    return result
  }
  assert.equal(git('init','-q').status,0)
  if (enabled) assert.equal(git('config','--local','core.hooksPath','.githooks').status,0)
  for (const dir of ['.githooks','scripts','artifacts','docs']) mkdirSync(join(cwd,dir))
  for (const file of ['.gitignore','.githooks/pre-commit','scripts/repository.mjs','scripts/hooks.mjs'])
    copyFileSync(new URL('../'+file,import.meta.url),join(cwd,file))
  chmodSync(join(cwd,'.githooks/pre-commit'),0o755)
  const hooks = (...args)=>spawnSync(process.execPath,['scripts/hooks.mjs',...args],{cwd,env,encoding:'utf8'})
  return {git,hooks,put:(name,value)=>writeFileSync(join(cwd,name),value)}
}

test('first-run notification leaves Git untouched, explicit opt-in enables a working hook', t=>{
  const {git,hooks,put} = fixture(t,false)
  assert.match(hooks().stdout,/未启用.*hooks:enable/)
  assert.equal(git('config','--local','--get','core.hooksPath').status,1)
  assert.equal(hooks('--enable').status,0)
  assert.match(hooks('--enable').stdout,/已启用/)
  assert.equal(git('config','--local','--get','core.hooksPath').stdout.trim(),'.githooks')
  put('dsh-session-example.zip','private')
  assert.equal(git('add','-f','dsh-session-example.zip').status,0)
  assert.match(git('commit','-qm','reject').stderr,/禁止提交/)
})

test('existing default hooks and custom global hooks are preserved',t=>{
  const {git,hooks,put} = fixture(t,false)
  put('.git/hooks/pre-push','#!/bin/sh\nexit 0\n')
  assert.equal(hooks('--enable').status,1)
  assert.equal(git('config','--global','core.hooksPath','other-hooks').status,0)
  assert.equal(hooks().status,0)
  assert.match(hooks('--enable').stderr,/保留现有/)
  assert.equal(git('config','--get','core.hooksPath').stdout.trim(),'other-hooks')
  assert.equal(git('config','--local','--get','core.hooksPath').status,1)
})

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

test('real linked checkout stays isolated, while forced gitlinks and loose files are blocked',t=>{
  const {git,put} = fixture(t)
  const run = (...args)=>{
    const result = git(...args)
    assert.equal(result.status,0,result.stderr)
    return result.stdout.trimEnd()
  }
  const path = '.agents/worktrees/dsh-demo'
  run('add','-A')
  run('commit','-qm','base')
  run('update-ref','refs/remotes/origin/main','HEAD')
  run('worktree','add','-qb','topic',path)
  put(`${path}/feature.md`,'feature')
  run('-C',path,'add','feature.md')
  run('-C',path,'commit','-qm','feature')
  assert.equal(git('-C',path,'merge-base','--is-ancestor','HEAD','refs/remotes/origin/main').status,1)
  run('merge-base','--is-ancestor','HEAD','refs/remotes/origin/main')
  run('add','-A')
  assert.equal(run('status','--porcelain'),'')
  run('add','-f','--',path)
  assert.match(run('ls-files','--stage','--',path),/^160000 /)
  assert.match(git('commit','-qm','reject').stderr,/160000.*独立工作树/)
  run('restore','--staged','--',path)
  run('worktree','remove',path)
  put('.agents/worktrees/report.txt','local')
  run('add','-f','.agents/worktrees/report.txt')
  assert.match(git('commit','-qm','reject').stderr,/report\.txt.*独立工作树/)
})

test('gitlinks outside the worktree pool require a matching staged submodule declaration',t=>{
  const {git,put} = fixture(t)
  assert.equal(git('add','-A').status,0)
  assert.equal(git('commit','-qm','base').status,0)
  const id = git('rev-parse','HEAD').stdout.trim()
  assert.equal(git('update-index','--add','--cacheinfo',`160000,${id},vendor/demo`).status,0)
  const module = '[submodule "demo"]\npath = vendor/demo\nurl = ../demo.git\n'
  put('.gitmodules',module)
  assert.match(git('commit','-qm','reject').stderr,/160000.*未在暂存/)
  assert.equal(git('add','.gitmodules').status,0)
  put('.gitmodules','')
  const result = git('commit','-qm','allow')
  assert.equal(result.status,0,result.stderr)
})
