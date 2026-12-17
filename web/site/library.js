export function link(id, anchor = '') {
  return (id ? '/?doc=' + encodeURIComponent(id) : '/') + (anchor ? '#' + encodeURIComponent(anchor) : '')
}

export function decode(value) {
  try { return decodeURIComponent(value) } catch { return value }
}

export async function request(url, signal) {
  const response = await fetch(url, { signal, cache: 'no-store' })
  if (!response.ok) {
    const error = new Error((await response.text()).slice(0, 200) || `读取失败 (${response.status})`)
    error.status = response.status
    throw error
  }
  return response
}

export function load(key, fallback) {
  try { return JSON.parse(localStorage.getItem(key)) ?? fallback } catch { return fallback }
}

export function save(key, value) {
  try { localStorage.setItem(key, JSON.stringify(value)); return true } catch { return false }
}

export function tree(library) {
  const roots = library.sources.map(({ name, id }) => ({ name, id, children: [], count: 0 }))
  const sources = new Map(roots.map(node => [node.id, node]))
  const priority = ['index.md', 'readme.md', 'agents.md']
  const ordered = []
  const ancestry = new Map()
  const paths = new Map()
  for (const doc of library.docs) {
    let node = sources.get(doc.sourceId)
    if (!node) continue
    node.count++
    const parts = doc.path.split('/')
    const filename = parts.pop()
    const parents = [node]
    for (const name of parts) {
      let sub = node.children.find(n => n.children && n.name === name)
      if (!sub) {
        sub = { name, children: [] }
        node.children.push(sub)
      }
      node = sub
      parents.push(node)
    }
    ancestry.set(doc.id, parents)
    paths.set(doc.sourceId + '/' + doc.path.toLowerCase(), doc.id)
    const rank = priority.indexOf(filename.toLowerCase())
    let child = doc
    if (rank !== -1 && (!node.doc || rank < node.rank)) {
      child = node.doc
      node.doc = doc
      node.rank = rank
    }
    if (child) node.children.push({ name: child.title, doc: child })
  }
  function visit(node) {
    if (node.doc) ordered.push(node.doc)
    node.children?.forEach(visit)
  }
  roots.forEach(visit)
  return { roots, ordered, ancestry, paths }
}

export function first(node) {
  return node.doc || (node.children?.length ? first(node.children[0]) : null)
}

export function relativeLink(page, paths, href) {
  if (!page || !paths) return null
  const [url, anchor] = href.split('#')
  const path = decode(url.split('?')[0]).replaceAll('\\', '/')
  if (!path) return link(page.id, decode(anchor || ''))
  const parts = path.startsWith('/') ? [] : page.path.split('/').slice(0, -1)
  for (const part of path.split('/')) {
    if (!part || part === '.') continue
    if (part === '..') {
      if (!parts.length) return null
      parts.pop()
    } else parts.push(part)
  }
  const target = parts.join('/').toLowerCase().replace(/\.html$/, '.md')
  for (const suffix of ['', '.md', '/index.md', '/readme.md', '/agents.md']) {
    const id = paths.get(page.sourceId + '/' + (target + suffix).replace(/^\//, ''))
    if (id) return link(id, decode(anchor || ''))
  }
  return null
}
