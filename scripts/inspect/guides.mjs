import { existsSync, readFileSync, readdirSync } from 'node:fs'
import { dirname, join } from 'node:path'

// Only check explicit repository paths. Short filenames in prose may be examples.
export function guides(root) {
  const load = file => readFileSync(join(root, file), 'utf8').replaceAll('\r\n','\n')
  const index = load('AGENTS.md')
  const folder = '.agents/skills'
  const skills = readdirSync(join(root, folder),{withFileTypes:true})
    .filter(entry=>entry.isDirectory() && !entry.name.startsWith('.')).map(entry=>entry.name)
  const scopes = new Set(load('scripts/test.ps1').match(/ValidateSet\(([^)]+)\)/)?.[1].match(/\w+/g))
  const errors = [], warnings = []
  function validate(file, text) {
    const references = /`((?:src|tests|web|docs|scripts|installer|\.github)\/[\w./-]+)`|\]\((?!https?:)([^)#]+)(?:#[^)]*)?\)/g
    for (const [,code,link] of text.matchAll(references)) {
      const path = code || link
      const base = code ? root : join(root, dirname(file))
      if (!existsSync(join(base,path))) errors.push(`${file} 引用的路径不存在 ${path}`)
    }
    for (const [,scope] of text.matchAll(/-Scope (\w+)/g))
      if (!scopes.has(scope)) errors.push(`${file} 未知测试范围 ${scope}`)
    for (const [,name] of text.matchAll(/`(zhiyu-[a-z-]+|workspace-hygiene)`/g))
      if (!skills.includes(name)) errors.push(`${file} 引用了不存在的技能 ${name}`)
  }
  validate('AGENTS.md', index)
  for (const skill of skills) {
    const file = `${folder}/${skill}/SKILL.md`
    const text = load(file)
    const meta = text.match(/^---\n([\s\S]*?)\n---(?:\n|$)/)?.[1] ?? ''
    if (meta.match(/^name: *(.+)$/m)?.[1].trim() !== skill || !/^description: *\S/m.test(meta))
      errors.push(`${file} 请核对技能名称和描述`)
    if (!index.includes('`'+skill+'`')) warnings.push(`AGENTS.md 尚未列出 ${skill}`)
    validate(file, text)
  }
  return {count:skills.length,errors,warnings}
}
