import { execFileSync } from 'node:child_process'

// Inspect the index, including forced additions. Use object IDs for sizes so a
// later edit, rename or deletion in the working tree cannot mask a large blob.
function git(args, input) {
  return execFileSync('git', args, {input,encoding:'utf8',maxBuffer:32*1024*1024})
}

function reason(path) {
  const name = path.split('/').at(-1)
  if (/(^|\/)(?:bin|obj|node_modules|dist|artifacts|coverage|\.vs|\.cache|\.playwright|playwright-report|test-results|__pycache__|.*\.webview2|ebwebview|user data)\//i.test(path) ||
      /^(?:\.?te?mp|scratch|test-local)\//i.test(path)) return '构建或临时目录'
  if (/^dsh-session-.*\.zip$/i.test(name)) return '会话导出'
  if (/^(?:ai|libraries|credentials|secrets|知屿备份-.*)\.json(?:\.|$)|^\.env(?:\.|$)|^id_(rsa|ed25519)$|\.(pem|pfx|p12|key|snk|kdbx)$/i.test(name)) return '本机配置或密钥'
  if (/\.(onnx|gguf|safetensors|pdb|dll|exe|msi|msix|pyc|log|trace|dmp|tmp|bak|sqlite3?|db)$|\.exe\.sha256$/i.test(name)) return '模型、二进制或运行数据'
  if (/^screenshot.*\.(png|jpe?g|webp)$/i.test(path)) return '根目录截图'
}

const rows = git(['ls-files','--stage','-z']).split('\0').filter(Boolean).map(row=>{
  const split = row.indexOf('\t')
  const [mode,oid,stage] = row.slice(0,split).split(' ')
  if (stage !== '0') throw Error('暂存区包含未解决的冲突')
  return {mode,oid,path:row.slice(split+1)}
})
const blobs = rows.filter(r=>r.mode !== '160000')
const sizes = git(['cat-file','--batch-check=%(objectsize)'],blobs.map(r=>r.oid+'\n').join('')).trim().split('\n')
let blocked = 0
for (const [i,{path}] of blobs.entries()) {
  const size = Number(sizes[i])
  if (!Number.isSafeInteger(size)) throw Error(`无法检查索引对象 ${JSON.stringify(path)}`)
  const issue = reason(path)
  if (issue) {
    console.error(`禁止提交 · ${JSON.stringify(path)} · ${issue}`)
    blocked++
  } else if (size >= 5*1024*1024 || /\.(?:png|jpe?g|webp|zip|7z|rar)$/i.test(path)) {
    console.warn(`提醒 · ${JSON.stringify(path)} · ${(size/1048576).toFixed(2)} MiB，请确认是项目资源`)
  }
}
if (blocked) {
  console.error('请核对 git diff --cached --stat，移除不应提交的条目并保留本地文件。')
  process.exitCode = 1
} else console.log(`Git 索引检查通过 · ${blobs.length} 个文件`)
