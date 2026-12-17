import MarkdownIt from 'markdown-it'
import mk from '@vscode/markdown-it-katex'
import hljs from 'highlight.js/lib/common'
import DOMPurify from 'dompurify'
import { decode, relativeLink, link } from './library.js'

const md = new MarkdownIt({ html: false, linkify: true })
md.use(mk.default || mk, { throwOnError: false, trust: false })
const escape = md.utils.escapeHtml

// CommonMark treats punctuation followed immediately by Han text as an opener.
// Relax only the matching ** delimiters after tokenization, never raw code or URLs.
md.inline.ruler2.before('balance_pairs', 'cjk_strong', state => {
  const adjust = delimiters => {
    for (let i = 0; i < delimiters.length; i++) {
      const first = delimiters[i]
      if (first.marker !== 42 || first.length !== 2) continue
      const second = delimiters[++i]
      if (!second) break
      const before = state.tokens[first.token-1]?.content || ''
      const after = state.tokens[second.token+1]?.content || ''
      if (/[。！？；：、，…“”‘’《》「」『』【】（）,.!?;:"'][ \t]*$/u.test(before) && /^[\p{Script=Han}“‘「『《【（]/u.test(after)) {
        first.close = second.close = true
      }
      if (/\p{Script=Han}$/u.test(before) && /^[“‘「『《【（"']/u.test(after)) {
        first.open = second.open = true
      }
    }
  }
  adjust(state.delimiters)
  for (const meta of state.tokens_meta) if (meta?.delimiters) adjust(meta.delimiters)
})

// Standard links, escaped brackets, inline code, math and fenced blocks take precedence.
md.inline.ruler.after('link', 'citation', (state, silent) => {
  if (!state.env.sourceMap || silent || state.linkLevel || state.src[state.pos] !== '[') return false
  const match = /^\[([1-9]\d{0,8})\](?!\()/.exec(state.src.slice(state.pos))
  if (!match || !state.env.sourceMap.has(+match[1])) return false
  const token = state.push('citation', '', 0)
  token.content = match[0]
  token.meta = +match[1]
  state.pos += match[0].length
  return true
})
md.renderer.rules.citation = (tokens, i, options, env) => {
  const source = env.sourceMap.get(tokens[i].meta)
  return `<a class="citation" href="${escape(link(source.id,source.anchor))}" title="${escape(source.detail)}">${tokens[i].content}</a>`
}

export function citedNumbers(text, sourceMap) {
  const used = new Set()
  if (sourceMap.size && text.includes('[')) {
    for (const token of md.parse(text, {sourceMap})) {
      for (const child of token.children || []) if (child.type === 'citation') used.add(child.meta)
    }
  }
  return used
}
md.renderer.rules.fence = (tokens, i) => {
  const { content, info } = tokens[i]
  const language = info.trim().split(/\s+/)[0]
  if (/^(mermaid|mmd)$/i.test(language)) return `<div class="diagram"><pre>${escape(content)}</pre></div>`
  const html = hljs.getLanguage(language) ? hljs.highlight(content, { language }).value : escape(content)
  return `<div class="code"><small>${escape(language)}</small><button class="copy">复制</button><pre><code>${html}</code></pre></div>`
}
md.renderer.rules.table_open = () => '<div class="table-wrap"><table>'
md.renderer.rules.table_close = () => '</table></div>'

export function render(text, page, paths, sourceMap) {
  const env = { sourceMap }
  const tokens = md.parse(text, env)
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
  const html = DOMPurify.sanitize(md.renderer.render(tokens, md.options, env), { ADD_ATTR: ['target'] })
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
      const themed = text.replace(/\bmmdaccentline\b/g, dark ? '#94baff' : '#3459bd')
        .replace(/\bmmdaccent\b/g, dark ? '#27355a' : '#e9efff')
      const result = await mermaid.render(seq, themed)
      if (node.dataset.seq !== seq) continue
      node.innerHTML = DOMPurify.sanitize(result.svg, { USE_PROFILES: { svg: true, svgFilters: true },
        FORBID_TAGS: ['a', 'image', 'foreignObject'], ADD_ATTR: ['dominant-baseline'] })
      node.title = '点击放大图表'
    } catch { node.title = '图表无法解析，显示源码' }
  }
}

export async function copy(text) {
  let timer
  try {
    await Promise.race([navigator.clipboard.writeText(text), new Promise((_, reject) => { timer = setTimeout(reject, 1000) })])
  } catch {
    const input = document.createElement('textarea')
    const active = document.activeElement
    input.style.cssText = 'position:fixed;opacity:0;top:0;left:0'
    input.value = text
    document.body.append(input)
    input.select()
    try { if (!document.execCommand('copy')) throw new Error('复制失败') }
    finally { input.remove(); active?.focus({preventScroll:true}) }
  } finally { clearTimeout(timer) }
}
