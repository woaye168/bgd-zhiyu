import MarkdownIt from 'markdown-it'
import mk from '@vscode/markdown-it-katex'
import hljs from 'highlight.js/lib/common'
import DOMPurify from 'dompurify'
import { decode, relativeLink } from './library.js'

const md = new MarkdownIt({ html: false, linkify: true })
md.use(mk.default || mk, { throwOnError: false, trust: false })
const escape = md.utils.escapeHtml
md.renderer.rules.fence = (tokens, i) => {
  const { content, info } = tokens[i]
  const language = info.trim().split(/\s+/)[0]
  if (language === 'mermaid') return `<div class="diagram"><pre>${escape(content)}</pre></div>`
  const html = hljs.getLanguage(language) ? hljs.highlight(content, { language }).value : escape(content)
  return `<div class="code"><small>${escape(language)}</small><button class="copy">复制</button><pre><code>${html}</code></pre></div>`
}
md.renderer.rules.table_open = () => '<div class="table-wrap"><table>'
md.renderer.rules.table_close = () => '</table></div>'

export function render(text, page, paths) {
  const tokens = md.parse(text, {})
  const headings = []
  const seen = new Set()
  for (const [i, token] of tokens.entries()) {
    if (page && token.type === 'heading_open') {
      const inline = tokens[i+1]
      const title = inline.children.map(child => child.content).join('').trim()
      const base = title.toLowerCase().replace(/[^\p{L}\p{N}\s_-]/gu, '').trim().replace(/\s+/g, '-')
      let slug = base, n = 1
      while (seen.has(slug)) slug = base + '-' + n++
      seen.add(slug)
      const id = `h-${headings.length + 1}`
      token.attrSet('id', id)
      headings.push({ id, title, slug, level: Number(token.tag[1]) })
    }
    for (const child of token.children || []) {
      if (child.type === 'image') {
        const src = child.attrGet('src') || ''
        if (!page || /^(?:[a-z]+:|\/\/)/i.test(src)) {
          child.type = 'text'
          child.children = null
          continue
        }
        const path = decode(src.split(/[?#]/)[0])
        child.attrSet('src', '/api/image?' + new URLSearchParams({ id: page.id, path }))
        child.attrSet('loading', 'lazy')
      } else if (child.type === 'link_open') {
        const href = child.attrGet('href') || ''
        if (/^(?:https?:|mailto:|\/\/)/i.test(href)) {
          child.attrSet('target', '_blank')
          child.attrSet('rel', 'noreferrer noopener')
        } else {
          const resolved = relativeLink(page, paths, href)
          if (resolved) child.attrSet('href', resolved)
          else child.attrs = [['title', '未找到对应文档']]
        }
      }
    }
  }
  const html = DOMPurify.sanitize(md.renderer.render(tokens, md.options, {}), { ADD_ATTR: ['target'] })
  return { headings, html }
}

let sequence = 0
export async function diagrams(root, dark) {
  const nodes = root.querySelectorAll('.diagram')
  if (!nodes.length) return
  const { default: mermaid } = await import('mermaid')
  mermaid.initialize({ startOnLoad: false, securityLevel: 'strict', htmlLabels: false,
    suppressErrorRendering: true, theme: dark ? 'dark' : 'default' })
  for (const node of nodes) {
    if (!node.isConnected) continue
    const text = node.dataset.text ?? node.textContent
    node.dataset.text = text
    const seq = 'diagram' + sequence++
    node.dataset.seq = seq
    try {
      const result = await mermaid.render(seq, text)
      if (node.dataset.seq !== seq) continue
      node.innerHTML = DOMPurify.sanitize(result.svg, { USE_PROFILES: { svg: true, svgFilters: true },
        FORBID_TAGS: ['a', 'image', 'foreignObject'], ADD_ATTR: ['dominant-baseline'] })
      node.title = '点击放大图表'
    } catch { node.title = '图表无法解析，显示源码' }
  }
}

export async function copy(text) {
  try { await navigator.clipboard.writeText(text) } catch {
    const input = document.createElement('textarea')
    input.value = text
    document.body.append(input)
    input.select()
    const ok = document.execCommand('copy')
    input.remove()
    if (!ok) throw new Error('复制失败')
  }
}
