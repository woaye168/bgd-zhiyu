import test from 'node:test'
import assert from 'node:assert/strict'
import { mkdirSync, mkdtempSync, writeFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { callers } from './inspect/calls.mjs'
import { compare, handlers } from './inspect/host.mjs'
import { guides } from './inspect/guides.mjs'
import { inspect } from './inspect.mjs'

const bridge = `import {request as send} from '../manager/bridge.js'\n`
const editor = code => callers('web/editor/文 稿.vue', `<script setup>\r\n${bridge}${code}</script>`)
const save = `switch (action) { case "save": var text = data.GetProperty("text"); break; }`
function check(code, host = save) {
  const {calls, dynamic} = editor(code)
  return compare(calls, handlers('editor','test.cs',host),dynamic)
}

test('separate the two WebView save operations and preserve caller line numbers', () => {
  const lookup = group => inspect(group).endpoints.find(e=>e.name === 'save')
  assert.match(lookup('manager').at, /Program\.cs:/)
  assert.match(lookup('editor').at, /EditorWindow\.cs:/)
  assert.deepEqual(editor(`send('save',{text:'private'})`).calls,
    [{name:'save', at:'web/editor/文 稿.vue:3', fields:['text']}])
})

test('renamed, missing, duplicate and commented out operations', () => {
  assert.match(check(`send('typo')`).errors[0], /typo/)
  assert.match(check(`send('save')`, `// ${save}\n/* ${save} */`).errors[0], /save/)
  assert.match(check('', save + save).errors[0], /重复/)
  assert.equal(check(`// send('typo')\nsend('save',{text})`).errors.length,0)
  assert.throws(()=>editor('send('))
})

test('unrelated and nested switches are not WebView registrations', () => {
  const host = `switch (mode) {case "save": break;} switch(action) {case "open": switch(kind) {case "save": break;} break;}`
  assert.deepEqual(handlers('manager','program.cs',host).map(e=>e.name),['open'])
})

test('known missing fields fail, spreads and dynamic actions are not guessed', () => {
  assert.match(check(`send('save',{typo})`).errors[0], /text/)
  assert.equal(check(`send('save',{...draft})`).errors.length,0)
  assert.equal(check('send(action)').warnings.length,1)
  const image = `if (msg.GetProperty("action").GetString()=="image") { msg.GetProperty("data").GetProperty("path"); }`
  assert.match(check(`send('image',{})`,image).errors[0], /path/)
})

test('dashboard template wrappers do not capture toolbar actions', () => {
  const vue = `<template><button @click="run('example')"/></template>`
  assert.equal(callers('web/manager/App.vue',vue).calls[0].name,'example')
  assert.equal(callers('web/editor/Toolbar.vue',vue).calls.length,0)
})

test('HTTP verb mismatch, dynamic query vs dynamic path', () => {
  const {calls,dynamic} = callers('web/site/chat.js',"fetch('/api/chat?q='+q); fetch(`/api/doc${part}`)")
  const host = handlers('site','Site.cs','app.MapPost("/api/chat", Handler);')
  const result = compare(calls,host,dynamic)
  assert.match(result.errors[0], /GET.*POST/)
  assert.equal(result.warnings.length,1)
  const both = [...host, ...handlers('site','Site.cs','app.MapGet("/api/chat", Handler);')]
  assert.equal(compare(calls,both,dynamic).errors.length,0)
})

test('bad guide metadata, paths, test scopes and references', t => {
  const root = mkdtempSync(join(tmpdir(),'zhiyu-guides-'))
  t.after(()=>rmSync(root,{recursive:true,force:true}))
  const folder = '.agents/skills/zhiyu-demo'
  mkdirSync(join(root,folder),{recursive:true})
  mkdirSync(join(root,'scripts'))
  writeFileSync(join(root,'scripts/test.ps1'),"[ValidateSet('Editor')]")
  writeFileSync(join(root,'AGENTS.md'),'`zhiyu-demo` `zhiyu-gone` [link](docs/missing.md)')
  writeFileSync(join(root,folder,'SKILL.md'),'---\nname: wrong\n---\n`src/moved.cs` `-Scope Wrong` `-Scope Editor`')
  assert.equal(guides(root).errors.length,5)
  mkdirSync(join(root,'.agents/skills/workspace-hygiene'))
  writeFileSync(join(root,'.agents/skills/workspace-hygiene/SKILL.md'),'---\nname: workspace-hygiene\ndescription: Workspace cleanup\n---\n')
  const result = guides(root)
  assert.equal(result.count,2)
  assert.equal(result.errors.length,5)
  assert.match(result.warnings[0],/workspace-hygiene/)
})
