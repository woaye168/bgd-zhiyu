import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { linkSync, mkdirSync, mkdtempSync, rmSync, symlinkSync, truncateSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { test } from 'node:test'
import { fileURLToPath } from 'node:url'

const script = fileURLToPath(new URL('./publish-check.mjs', import.meta.url))
function check(...args) {
  const result = spawnSync(process.execPath, [script, ...args], { encoding: 'utf8' })
  if (result.error) throw result.error
  return result
}

function fixture(t) {
  const base = mkdtempSync(join(tmpdir(), 'zhiyu-publish-'))
  t.after(() => rmSync(base, { recursive: true, force: true }))
  const root = join(base, '知屿 [Test]')
  function add(name) {
    const file = join(root, name)
    mkdirSync(dirname(file), { recursive: true })
    writeFileSync(file, 'fixture')
    return file
  }
  add('Zhiyu.exe')
  return { base, root, add }
}

test('realistic runtime, WebView2 binaries and bundled web assets are quiet', t => {
  const { root, add } = fixture(t)
  const files = ['createdump.exe', 'Zhiyu.deps.json', 'Zhiyu.runtimeconfig.json', 'Zhiyu-LICENSE.txt', 'zhiyu.ico',
    'Microsoft.CSharp.dll', 'System.Security.Cryptography.Csp.dll', 'Microsoft.Web.WebView2.Core.xml',
    'Microsoft.Web.WebView2.WinForms.dll', 'runtimes/win-x64/native/WebView2Loader.dll', 'onnxruntime.lib',
    'zh-Hans/Zhiyu.resources.dll', 'web/site/index.html', 'web/assets/editor-H67.css', 'web/assets/site-A6t.js',
    'web/assets/KaTeX_Main-Bold.ttf', 'web/assets/icon.png', 'web/assets/logo.svg']
  files.forEach(add)
  const result = check(root)
  assert.equal(result.status, 0, result.stderr)
  assert.equal(result.stderr, '')
  assert.ok(result.stdout.includes(`${files.length + 1} 个文件`))
})

test('reject private, diagnostic, project and installer files at any depth', t => {
  const { root, add } = fixture(t)
  const files = ['ai.json', 'LIBRARIES.JSON', 'zhiyu.log.1', 'error.LOG', '会话导出.ZIP', 'test.png',
    'web/assets/visual.png', 'web/screenshot.jpg', 'web/assets/chat.png', '.env.local', 'credentials.json',
    'key.pem', 'signing.pfx', 'test.key', 'notes.md', 'test.CSV', 'file.docx', 'data.xlsx', 'test.txt', '.npmrc',
    'model.onnx', 'Zhiyu.csproj', 'Program.cs', 'web/site/Main.vue', 'web/assets/chunk.js.map', 'main.js',
    'BGD-Zhiyu-v0.3.0-win-x64-Setup.exe', 'setup.exe.sha256', 'old/setup.msi', 'nested/Zhiyu.exe']
  const dirs = ['nested/Zhiyu.exe.WebView2', '.WebView2', 'profile', 'tests', '.git', 'node_modules', `test-${'a'.repeat(32)}`]
  files.forEach(add)
  dirs.forEach(dir => mkdirSync(join(root, dir), { recursive: true }))
  const result = check(root)
  assert.equal(result.status, 1)
  for (const path of [...files, ...dirs]) assert.ok(result.stderr.includes(`· ${path} ·`), path)
  assert.equal(result.stdout, '')
})

test('large runtime files and unfamiliar additions only warn', t => {
  const { root, add } = fixture(t)
  truncateSync(add('large.dll'), 32 * 1024 * 1024)
  add('data/unknown.bin')
  const result = check(root)
  assert.equal(result.status, 0, result.stderr)
  assert.match(result.stderr, /large\.dll.*超大文件/)
  assert.match(result.stderr, /data\/unknown\.bin.*非常规发布文件/)
})

test('links including a junction in the root path cannot escape the tree', t => {
  const { root, base } = fixture(t)
  const outside = join(base, 'outside')
  mkdirSync(outside)
  writeFileSync(join(outside, 'Zhiyu.exe'), 'fixture')
  writeFileSync(join(outside, 'outside.log'), 'fixture')
  const link = join(root, 'linked')
  symlinkSync(outside, link, 'junction')
  mkdirSync(join(outside, 'subdir'))
  linkSync(join(outside, 'Zhiyu.exe'), join(root, 'hard.dll'))
  for (const path of [link, join(link, 'subdir'), root]) {
    const result = check(path)
    assert.equal(result.status, 1)
    assert.match(result.stderr, /链接或重定向路径/)
    assert.doesNotMatch(result.stderr, /outside\.log/)
    if (path === root) assert.match(result.stderr, /hard\.dll.*硬链接/)
  }
})

test('invalid input and missing executable fail closed', t => {
  const { root, base } = fixture(t)
  for (const args of [[], [root, root], [join(base, 'missing')], [join(root, 'Zhiyu.exe')], [base]]) {
    const result = check(...args)
    assert.equal(result.status, 1)
    assert.notEqual(result.stderr, '')
  }
})
