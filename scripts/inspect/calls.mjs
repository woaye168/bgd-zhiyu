import { babelParse, parse, walk } from 'vue/compiler-sfc'

// Report field names only. Values may contain private configuration or document text.
function payload(node) {
  if (!node) return []
  if (node.type !== 'ObjectExpression') return ['…']
  return node.properties.map(p => p.computed ? '…' : p.key?.name ?? p.key?.value ?? '…')
}

function route(node, partial = false) {
  if (node?.type === 'BinaryExpression' && node.operator === '+') return route(node.left, true)
  const template = node?.type === 'TemplateLiteral'
  const prefix = template ? node.quasis[0].value.cooked : node?.value
  if (typeof prefix !== 'string') return
  // Only the part before '?' must be constant. Dynamic path segments remain unresolved.
  if ((partial || (template && node.expressions.length)) && !prefix.includes('?')) return
  return prefix.match(/^\/api\/([\w-]+)(?:\?|$)/)?.[1]
}

// Resolve imports and the small set of forwarding methods in the dashboard. In
// particular, run() on the editor toolbar has nothing to do with the WebView bridge.
export function callers(file, source) {
  const calls = [], dynamic = []
  const dashboard = file === 'web/manager/App.vue'
  const site = file.startsWith('web/site/')
  const names = new Set(dashboard ? ['run', 'service', 'update'] : [])
  function scan(code, startLine) {
    const ast = babelParse(code, {sourceType:'module', startLine})
    for (const item of ast.program.body) {
      if (item.type !== 'ImportDeclaration' || !item.source.value.endsWith(site ? '/library.js' : '/bridge.js')) continue
      for (const s of item.specifiers) if (s.imported?.name === 'request') names.add(s.local.name)
    }
    walk(ast, {enter(node) {
      const at = `${file}:${node.loc.start.line}`
      if (site && node.type === 'CallExpression' && node.callee.property?.name === 'attrSet' && node.arguments[0]?.value === 'src') {
        const name = route(node.arguments[1])
        if (name) calls.push({name, at, method:'GET'})
      }
      if (dashboard && node.type === 'VariableDeclarator' && node.id.name === 'settings') {
        for (const row of node.init.elements ?? []) {
          const key = row?.elements?.[0]
          if (key?.type === 'StringLiteral') calls.push({name:key.value, at:`${file}:${key.loc.start.line}`})
        }
      }
      if (node.type !== 'CallExpression') return
      const fn = node.callee.name
      const [key, data] = node.arguments
      if (!names.has(fn) && !(site && fn === 'fetch' && file !== 'web/site/library.js')) return
      if (site) {
        const name = route(key)
        const method = data?.properties?.find(p => (p.key?.name ?? p.key?.value) === 'method')
        const verb = method ? method.value?.value?.toUpperCase?.() : 'GET'
        if (name && verb) calls.push({name, at, method:verb})
        else dynamic.push(at)
      } else if (key?.type === 'StringLiteral') {
        calls.push({name:key.value, at, fields:fn === 'service' ? ['id'] : payload(data)})
      } else if (!(dashboard && key?.name === 'action')) dynamic.push(at)
    }})
  }
  if (file.endsWith('.vue')) {
    const {descriptor, errors} = parse(source, {filename:file})
    if (errors.length) throw new Error(`${file} ${errors[0].message}`)
    for (const block of [descriptor.script, descriptor.scriptSetup]) if (block) scan(block.content, block.loc.start.line)
    function events(node) {
      for (const prop of node.props ?? []) {
        if (prop.name === 'on' && prop.exp) scan(prop.exp.content, prop.exp.loc.start.line)
      }
      for (const child of node.children ?? []) events(child)
    }
    if (dashboard && descriptor.template) events(descriptor.template.ast)
  } else scan(source, 1)
  return {calls, dynamic}
}
