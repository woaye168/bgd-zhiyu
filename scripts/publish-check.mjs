import { lstatSync, readdirSync, realpathSync } from 'node:fs'
import { join, relative, resolve } from 'node:path'

const MiB = 1024 * 1024
const forbiddenDirs = /^(?:.*\.webview2|webview2|ebwebview|user data|profiles?|logs?|sessions?|screenshots?|models|\.git|\.github|\.agents|\.ssh|node_modules|src|scripts|tests?|(?:desktop|test|smoke)-[a-f0-9]{32}|docs|installer|artifacts|bin|obj)$/i
const screenshots = /^(?:files|conflict|manager|reader|settings|ai|chat|workbook|word|visual)\.png$|screenshot|截图/i
const credentials = /(?:^|[._-])(?:env|npmrc|secrets?|credentials?|api[-_]?keys?|private[-_]?keys?|passwords?|tokens?|id_rsa|id_ed25519)(?:[._-]|$)|\.(?:key|pem|pfx|p12|snk|jks|kdbx)$/i
const documents = /\.(?:md|markdown|mdx|csv|tsv|txt|docx?|xlsx?|pptx?|pdf|rtf|odt|ods)$/i
const sources = /\.(?:cs|csproj|slnx?|props|targets|vue|tsx?|jsx|map|ps1|psm1|cmd|bat|sh|py|iss|ya?ml)$|^package(?:-lock)?\.json$/i

function blocked(path, name) {
  if (/\.log(?:\.\d+)?$|\.(?:dmp|jsonl|sqlite3?|db|onnx|safetensors|gguf)$/i.test(name)) return '日志、数据或模型'
  if (/^(?:ai|libraries|settings|config|profile|finished|tokenizer|知屿备份-.*)\.json(?:\.|$)/i.test(name)) return '配置文件'
  if (credentials.test(name) && !/\.(dll|lib)$/i.test(name)) return '凭据或密钥'
  if (/\.(zip|7z|rar|tar|gz|msi|msix|exe(?:\.sha256)?)$/i.test(name) && !/^(?:zhiyu|createdump)\.exe$/i.test(path)) return '压缩包、安装包或额外程序'
  if (/\.(png|jpe?g|webp|bmp|gif)$/i.test(name) && (!/^web\//i.test(path) || screenshots.test(name))) return '疑似测试截图'
  if (documents.test(name) && !/^zhiyu-license\.txt$/i.test(path)) return '文档'
  if (sources.test(name) || (/\.[cm]?js$/i.test(name) && !/^web\//i.test(path))) return '工程源码'
}

function expected(path) {
  return /^(?:zhiyu\.exe|createdump\.exe|zhiyu-license\.txt|zhiyu\.ico|zhiyu\.(?:deps|runtimeconfig)\.json|microsoft\.web\.webview2\.\w+\.xml)$/i.test(path)
    || /\.(?:dll|lib)$/i.test(path)
    || /^web\/.+\.(?:html|css|m?js|woff2?|ttf|otf|svg|png|jpe?g|webp|gif|ico|wasm)$/i.test(path)
}

function check(root) {
  let count = 0, bytes = 0, app = false, errors = 0
  function reject(path, reason) {
    console.error(`禁止打包 · ${path || '.'} · ${reason}`)
    errors++
  }

  function visit(dir, name) {
    const path = dir ? `${dir}/${name}` : name
    const file = join(root, path)
    const stat = lstatSync(file)
    // Check each directory before listing it, including the root and Windows junctions.
    if (stat.isSymbolicLink() || relative(file, realpathSync.native(file))) return reject(path, '链接或重定向路径')
    if (stat.isDirectory()) {
      if (forbiddenDirs.test(name)) return reject(path, '配置、测试或工程目录')
      for (const child of readdirSync(file)) visit(path, child)
      return
    }
    if (!path || !stat.isFile() || stat.nlink > 1) return reject(path, '非普通路径或硬链接')
    const reason = blocked(path, name)
    if (reason) return reject(path, reason)
    if (/^zhiyu\.exe$/i.test(path)) app = true
    count++
    bytes += stat.size
    const large = stat.size >= 32 * MiB
    if (large || !expected(path))
      console.warn(`提醒 · ${path} · ${(stat.size / MiB).toFixed(2)} MiB · ${large ? '超大文件' : '非常规发布文件'}`)
  }

  visit('', '')
  if (!app) reject('Zhiyu.exe', '缺少主程序')
  if (errors) process.exitCode = 1
  else console.log(`发布检查通过 · ${count} 个文件 · ${(bytes / MiB).toFixed(2)} MiB`)
}

try {
  if (process.argv.length !== 3 || !process.argv[2]) throw Error('用法: node scripts/publish-check.mjs <publishdir>')
  check(resolve(process.argv[2]))
} catch (error) {
  console.error(`发布检查失败 · ${error.message}`)
  process.exitCode = 1
}
