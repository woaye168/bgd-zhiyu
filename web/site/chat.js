import { link } from './library.js'
import { citedNumbers } from './markdown.js'

// Stable offsets keep completed blocks mounted as the remaining text arrives.
export function splitStream(text) {
  const parts = []
  function prose(from, end) {
    // Commit long prose at safe paragraph boundaries. Keep list continuations,
    // display math, reference definitions and block quotes in the same block.
    const segment = text.slice(from,end)
    if (!segment.trim()) return
    let offset = 0
    if (segment.length > 768 && !/^(?:\s*\$\$|\s*\[.+?\]:|\s*>)/m.test(segment)) {
      for (const boundary of segment.matchAll(/\r?\n\r?\n(?=[\p{L}#])/gu)) {
        if (boundary.index - offset < 768) continue
        parts.push({ start:from+offset, text:segment.slice(offset,boundary.index) })
        offset = boundary.index + boundary[0].length
      }
    }
    parts.push({ start:from+offset, text:segment.slice(offset) })
  }
  let start = 0, fence = null
  const markers = /^ {0,3}(`{3,}|~{3,})([^\r\n]*)\r?$/gm
  for (const match of text.matchAll(markers)) {
    const [, ticks, info] = match
    if (!fence) {
      if (ticks[0] === '`' && info.includes('`')) continue
      prose(start,match.index)
      start = match.index
      fence = ticks
    } else if (!info.trim() && ticks.startsWith(fence)) {
      const end = match.index + match[0].length
      parts.push({ start, text:text.slice(start, end), code:true })
      start = end
      fence = null
    }
  }
  if (fence) parts.push({ start, text:text.slice(start), incomplete:true, code:true })
  else prose(start,text.length)
  return parts
}

export async function streamChat(body, signal, update) {
  const response = await fetch('/api/chat', { method:'POST', headers:{ 'Content-Type':'application/json' }, body:JSON.stringify(body), signal })
  if (!response.ok) throw new Error((await response.text()).slice(0,300) || `问答服务暂不可用 (${response.status})`)
  const reader = response.body.pipeThrough(new TextDecoderStream()).getReader()
  let rest = ''
  try {
    for (;;) {
      const { value, done } = await reader.read()
      const lines = (rest + (value || '')).split('\n')
      if (!done) rest = lines.pop()
      for (const line of lines) {
        if (!line.trim()) continue
        const item = JSON.parse(line)
        if (item.error) throw new Error(item.error)
        update(item)
      }
      if (done) break
    }
  } finally { reader.cancel().catch(() => {}) }
}

export function sourceGroups(item, paths = new Map()) {
  const sourceMap = new Map(), positions = new Map()
  for (const s of item.sources || []) {
    if (!s.id) continue
    const key = s.id + '#' + (s.anchor || '')
    const number = Number.isSafeInteger(s.number) && s.number > 0 ? s.number : null
    if (number && sourceMap.has(number)) continue
    if (!positions.has(key)) positions.set(key, { ...s, key, numbers:[], detail:[paths.get(s.id),s.title,s.anchor && '#'+s.anchor].filter(Boolean).join(' · ') })
    const source = positions.get(key)
    if (number) {
      sourceMap.set(number,source)
      source.numbers.push(number)
    }
  }
  const cited = sourceMap.size ? citedNumbers(item.content,sourceMap) : new Set()
  const groups = [{name:'引用出处', entries:[]},{name:'检索过的资料', entries:[]}]
  for (const source of positions.values()) {
    const used = source.numbers.filter(n => cited.has(n))
    source.label = (used.length ? used : source.numbers).map(n => `[${n}]`).join('')
    groups[used.length ? 0 : 1].entries.push(source)
  }
  for (const group of groups) group.documents = new Set(group.entries.map(s => s.id)).size
  return {sourceMap,groups:groups.filter(g => g.entries.length)}
}

export function exportMarkdown(title, history) {
  const blocks = history.map(item => {
    const sources = sourceGroups(item).groups.map(group => {
      const entries = group.entries.map(s => {
        const label = s.title.replace(/([\\[\]])/g, '\\$1')
        return `- ${s.label} [${label}](${location.origin}${link(s.id,s.anchor)})`
      })
      return `${group.name}\n\n${entries.join('\n')}`
    })
    return [`## ${item.role === 'user' ? '提问' : '星澜'}`, item.content, item.error,...sources].filter(Boolean).join('\n\n')
  })
  const blob = new Blob([`# ${title} · 星澜 Astra\n\n`,blocks.join('\n\n'),'\n'], { type:'text/markdown;charset=utf-8' })
  const a = document.createElement('a')
  a.href = URL.createObjectURL(blob)
  a.download = `星澜问答-${new Date().toISOString().slice(0,16).replace(/[T:]/g,'-')}.md`
  a.click()
  setTimeout(() => URL.revokeObjectURL(a.href), 3000)
}
