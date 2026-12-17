import { link } from './library.js'

// Stable offsets keep completed blocks mounted as the remaining text arrives.
export function splitStream(text) {
  const parts = []
  let start = 0, fence = null
  const markers = /^ {0,3}(`{3,}|~{3,})([^\r\n]*)\r?$/gm
  for (const match of text.matchAll(markers)) {
    const [, ticks, info] = match
    if (!fence) {
      if (ticks[0] === '`' && info.includes('`')) continue
      if (text.slice(start, match.index).trim()) parts.push({ start, text:text.slice(start, match.index) })
      start = match.index
      fence = ticks
    } else if (!info.trim() && ticks.startsWith(fence)) {
      const end = match.index + match[0].length
      parts.push({ start, text:text.slice(start, end) })
      start = end
      fence = null
    }
  }
  if (text.slice(start).trim()) parts.push({ start, text:text.slice(start), incomplete:!!fence })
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

export function exportMarkdown(title, history) {
  const blocks = history.map(item => {
    const sources = (item.sources || []).map(s => {
      const label = s.title.replace(/([\\[\]])/g, '\\$1')
      return `- [${label}](${location.origin}${link(s.id,s.anchor)})`
    })
    return [`## ${item.role === 'user' ? '提问' : '回答'}`, item.content, item.error,
      sources.length && `参考文档\n\n${sources.join('\n')}`].filter(Boolean).join('\n\n')
  })
  const blob = new Blob([`# ${title} · 知识库问答\n\n`,blocks.join('\n\n'),'\n'], { type:'text/markdown;charset=utf-8' })
  const a = document.createElement('a')
  a.href = URL.createObjectURL(blob)
  a.download = `知识库问答-${new Date().toISOString().slice(0,16).replace(/[T:]/g,'-')}.md`
  a.click()
  setTimeout(() => URL.revokeObjectURL(a.href), 3000)
}
