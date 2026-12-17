import { spawnSync } from 'node:child_process'
import { existsSync, lstatSync, readdirSync, realpathSync } from 'node:fs'
import { join, relative } from 'node:path'

// Installation and checks only report status. Never silently replace a user's
// hooks or configure an enclosing repository when using an unpacked source tree.
const enable = process.argv[2] === '--enable'
function git(...args) {
  const result = spawnSync('git',args,{encoding:'utf8'})
  if (result.error) throw result.error
  if (result.status === 1 && args[0] === 'config' && args[1] === '--get') return null
  if (result.status !== 0) throw Error(`git ${args[0]} 未成功，检查仓库和 Git 配置`)
  return result.stdout.trimEnd()
}

function hooksPath() {
  return git('rev-parse','--path-format=absolute','--git-path','hooks')
}

function status() {
  if (!existsSync('.git') || relative(realpathSync('.'),realpathSync(git('rev-parse','--show-toplevel'))))
    throw Error('请在独立的知屿 Git 工作区根目录启用检查')
  const script = join('.githooks','pre-commit')
  const entry = lstatSync(script,{throwIfNoEntry:false})
  if (!entry?.isFile() || !entry.size || lstatSync('.githooks').isSymbolicLink() ||
      (process.platform !== 'win32' && !(entry.mode & 0o111))) throw Error('项目提交钩子缺失或不可执行')
  const current = hooksPath()
  if (!relative(current,'.githooks')) return '项目提交检查已启用'
  if (git('config','--get','core.hooksPath') !== null ||
      (existsSync(current) && readdirSync(current).some(name=>!name.endsWith('.sample'))))
    throw Error('已保留现有 Git 钩子配置，请按需在原流程中调用 node scripts/repository.mjs')
  if (!enable) return '项目提交检查未启用。信任仓库钩子后，运行 npm run hooks:enable 启用'
  const trees = git('worktree','list','--porcelain').split('\n').filter(line=>line.startsWith('worktree '))
  if (trees.length > 1) throw Error('此仓库包含多个工作树，请先核对共享钩子配置')
  git('config','--local','core.hooksPath','.githooks')
  if (relative(hooksPath(),'.githooks')) throw Error('Git 未采用项目钩子目录，请核对配置优先级')
  return '已在本仓库启用提交检查'
}

try { console.log(status()) }
catch (error) {
  console.warn(`无法确认项目自动提交检查 · ${error.message}`)
  if (enable) process.exitCode = 1
}
