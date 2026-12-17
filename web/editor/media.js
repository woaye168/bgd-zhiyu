import DOMPurify from 'dompurify'
import katex from 'katex'
import 'katex/dist/katex.min.css'
import { request } from '../manager/bridge.js'

// Track the original spans so changing a description cannot rewrite the path,
// whitespace, optional title or angle brackets surrounding it.
export function imageFields(raw) {
  const open = /^([ \t]*)!\[((?:\\.|[^\\\]\n])*)\]\([ \t]*/.exec(raw)
  if (!open) return null
  const altStart = open[1].length + 2, altEnd = altStart + open[2].length
  const angle = raw[open[0].length] === '<'
  const pathStart = open[0].length + Number(angle)
  let end = pathStart, level = 0
  for (; end < raw.length; end++) {
    const char = raw[end]
    if (char === '\\') { end++; continue }
    if (angle) { if (char === '>') break; continue }
    if (char === '(') level++
    if (char === ')' && level-- === 0) break
    if (/\s/.test(char)) break
  }
  if (angle && raw[end] !== '>') return null
  if (!/^(?:[ \t]+(?:"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|\([^)]*\)))?[ \t]*\)[ \t]*$/.test(raw.slice(end + Number(angle)))) return null
  const unescape = text => text.replace(/\\([\\\[\]<>()])/g,'$1')
  return {
    alt:unescape(raw.slice(altStart,altEnd)), path:unescape(raw.slice(pathStart,end)),
    setAlt(value) { return raw.slice(0,altStart) + value.replace(/[\\\[\]]/g,'\\$&') + raw.slice(altEnd) },
    setPath(value) {
      const escaped = value.replace(/[\\<>]/g,'\\$&')
      const path = angle ? escaped : /[\s()]/.test(value) ? `<${escaped}>` : escaped
      return raw.slice(0,pathStart) + path + raw.slice(end)
    }
  }
}

async function image(raw) {
  const values = imageFields(raw)
  if (!values?.path) throw new Error('请填写图片的相对路径')
  const path = values.path.split(/[?#]/)[0].replaceAll('\\','/')
  if (!path.trim() || /^\s*(?:\/|[a-z][\w+.-]*:)/i.test(path) || /[\u0000-\u001f]/.test(path)) {
    throw new Error('仅预览本地相对路径的图片')
  }
  const uri = await request('image',{path})
  if (!/^data:image\/(?:png|gif|jpe?g|webp|bmp|avif);base64,/i.test(uri)) throw new Error('图片格式不支持预览')
  const img = document.createElement('img')
  img.alt = values.alt
  img.title = values.path
  img.src = uri
  await img.decode()
  return img
}

function formula(raw,inline) {
  const source = raw.trim()
  const pair = [['$$','$$'],['$','$'],['\\(','\\)'],['\\[','\\]']]
    .find(([open,close]) => source.startsWith(open) && source.endsWith(close) && source.length > open.length + close.length)
  if (!pair) throw new Error('请检查公式分隔符')
  const target = document.createElement('span')
  katex.render(source.slice(pair[0].length,-pair[1].length),target,{
    displayMode:!inline, trust:false, throwOnError:true, strict:'ignore', maxExpand:500, maxSize:30
  })
  return target
}

let graphId = 0, engine
async function graph(raw) {
  const lines = raw.trim().split(/\r?\n/)
  const fence = /^(`{3,}|~{3,})\s*(?:mermaid|mmd)\b/i.exec(lines[0])?.[1]
  if (!fence || !lines.at(-1).trim().startsWith(fence)) throw new Error('请检查 Mermaid 围栏')
  const text = lines.slice(1,-1).join('\n').trim()
  if (!text || text.length > 50000) throw new Error('图表为空或超过预览长度')
  if (!engine) engine = import('mermaid').then(({default:mermaid}) => {
    mermaid.initialize({ startOnLoad:false, securityLevel:'strict', htmlLabels:false,
      suppressErrorRendering:true, theme:'default', maxTextSize:50000 })
    return mermaid
  })
  const mermaid = await engine
  const {svg} = await mermaid.render(`hybrid-graph-${++graphId}`,text)
  const clean = DOMPurify.sanitize(svg,{RETURN_DOM_FRAGMENT:true,USE_PROFILES:{svg:true,svgFilters:true},
    FORBID_TAGS:['a','image','foreignObject','script','animate','set'],FORBID_ATTR:['href','xlink:href']})
  if (!clean.querySelector('svg')) throw new Error('图表预览不可用')
  return clean
}

export async function preview(kind,raw,inline) {
  if (kind === 'image') return image(raw)
  if (kind === 'math') return formula(raw,inline)
  if (kind === 'mermaid') return graph(raw)
  const code = document.createElement(inline ? 'code' : 'pre')
  code.textContent = raw
  return code
}
