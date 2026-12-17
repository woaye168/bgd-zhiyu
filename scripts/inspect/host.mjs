// Match the dispatch forms used by Zhiyu. Keep the line numbers of the original
// text and only retain simple string literals (message names, fields and paths).
function dispatchText(text) {
  return text.replace(/\/\/[^\n]*|\/\*[\s\S]*?\*\/|"""[\s\S]*?"""|@"(?:""|[^"])*"|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*'/g,
    value => /^"[\w/.-]+"$/.test(value) ? value : value.replace(/[^\n]/g, ' '))
}

// Only case labels at the top level of a message switch are bridge operations.
// A nested switch on a file type or option can reuse the same strings.
function bridgeLabels(code) {
  const labels = []
  const tokens = /\bswitch\s*\(\s*(?:action|msg\.GetProperty\("action"\)\.GetString\(\))\s*\)\s*\{|[{}]|\bcase\s+"([\w-]+)"\s*:|\bmsg\.GetProperty\("action"\)\.GetString\(\)\s*==\s*"([\w-]+)"/g
  const stack = []
  for (const token of code.matchAll(tokens)) {
    if (token[0].endsWith('{')) stack.push(token[0] !== '{')
    else if (token[0] === '}') stack.pop()
    else if (token[2] || stack.at(-1)) labels.push(token)
  }
  return labels
}

export function handlers(group, file, source) {
  const code = dispatchText(source)
  const matches = group === 'site'
    ? [...code.matchAll(/\bapp\.Map(Get|Post)\s*\(\s*"\/api\/([\w-]+)"/g)]
    : bridgeLabels(code)
  return matches.map((match, i) => {
    const at = `${file}:${code.slice(0,match.index).split('\n').length}`
    if (group === 'site') return {at, name:match[2], method:match[1].toUpperCase()}
    const body = code.slice(match.index, matches[i+1]?.index).split(/\b(?:break\s*;|default\s*:|await gate\.WaitAsync)/)[0]
    // Field() returns a fallback when omitted. Only GetProperty requires a key.
    const fields = [...body.matchAll(/\b(?:data|msg\.GetProperty\("data"\))\.GetProperty\(\s*"(\w+)"\s*\)/g)].map(m=>m[1])
    return {at, name:match[1] ?? match[2], fields:[...new Set(fields)]}
  })
}

export function compare(calls, endpoints, dynamic) {
  const errors = [], warnings = dynamic.map(at => `${at} 动态路径或操作名，需核对运行时取值`)
  const byName = new Map()
  for (const handler of endpoints) {
    const candidates = byName.get(handler.name) ?? []
    const previous = candidates.find(item => item.method === handler.method)
    if (previous) errors.push(`${handler.at} 与 ${previous.at} 重复注册 ${handler.name}`)
    candidates.push(handler)
    byName.set(handler.name, candidates)
  }
  for (const call of calls) {
    const candidates = byName.get(call.name)
    if (!candidates) {
      errors.push(`${call.at} 找不到 ${call.name} 对应处理分支，请核对名称和注册方式`)
      continue
    }
    const target = candidates.find(item => item.method === call.method)
    if (!target) {
      errors.push(`${call.at} ${call.name} 使用 ${call.method}，已注册 ${candidates.map(c=>c.method+' '+c.at).join(', ')}`)
      continue
    }
    if (call.fields && !call.fields.includes('…')) {
      for (const field of target.fields) if (!call.fields.includes(field))
        errors.push(`${call.at} ${call.name} 缺少 ${target.at} 读取的字段 ${field}`)
    }
  }
  return {errors, warnings}
}
