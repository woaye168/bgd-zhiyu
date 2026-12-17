import { Node } from '@tiptap/core'
import { closeHistory } from '@tiptap/pm/history'
import { imageFields, preview } from './media.js'
import './nodes.css'

const labels = {image:'图片',mermaid:'Mermaid',math:'公式',yaml:'文档头信息',html:'HTML',raw:'Markdown'}
const element = (tag, cls, text) => {
  const el = document.createElement(tag)
  el.className = cls
  if (text) el.textContent = text
  return el
}

function nodeView({ node, editor, getPos, view }) {
  const inline = node.isInline, tag = inline ? 'span' : 'div'
  const {kind} = node.attrs
  const label = labels[kind] || labels.raw
  const dom = element(tag,`hybrid-node ${inline ? 'hybrid-inline' : 'hybrid-block'}`)
  dom.dataset.kind = kind
  dom.contentEditable = 'false'
  const body = element(tag,'hybrid-preview')
  const controls = element(tag,'hybrid-controls')
  const toggle = element('button','hybrid-toggle')
  toggle.type = 'button'
  if (!inline) controls.append(element('span','hybrid-label',label))
  controls.append(toggle)
  dom.append(...(inline ? [body,controls] : [controls,body]))

  let current = node, version = 0, timeout, destroyed = false
  let panel, source, path, alt, imageForm, lastField
  function renderPreview(delay = 0) {
    clearTimeout(timeout)
    const epoch = ++version
    const raw = current.attrs.raw
    timeout = setTimeout(async () => {
      try {
        const output = await preview(kind,raw,inline)
        if (epoch !== version || destroyed) return
        body.replaceChildren(output)
        body.classList.remove('failed')
      } catch (error) {
        if (epoch !== version || destroyed) return
        const message = kind === 'image' ? '无法预览图片，请检查相对路径和文件。'
          : kind === 'math' ? '无法预览公式，请检查语法。' : '无法预览图表，请检查语法。'
        const warning = element('span','hybrid-error',message)
        warning.title = error.message
        body.replaceChildren(warning,element(inline ? 'code' : 'pre','hybrid-fallback',raw))
        body.classList.add('failed')
      }
    }, delay)
  }
  function syncFields() {
    if (!panel) return
    const {raw} = current.attrs
    // Do not touch an input's value while IME or selection is active unless an
    // undo or a different control really changed it.
    if (source.value !== raw) source.value = raw
    if (imageForm) {
      const values = imageFields(raw)
      imageForm.hidden = !values
      if (values && values.path !== path.value) path.value = values.path
      if (values && values.alt !== alt.value) alt.value = values.alt
    }
  }
  function updateLabel() {
    toggle.textContent = panel ? '收起' : editor.isEditable ? '编辑' : '源码'
    toggle.title = `${toggle.textContent}${label}${panel ? '' : '源码'}`
    toggle.setAttribute('aria-label',toggle.title)
    toggle.setAttribute('aria-expanded',String(!!panel))
    for (const input of panel?.querySelectorAll('textarea,input') || []) input.readOnly = !editor.isEditable
  }
  function commit(field) {
    if (!editor.isEditable || destroyed) return syncFields()
    const pos = getPos()
    if (pos == null || view.state.doc.nodeAt(pos) !== current) return
    const fields = imageFields(current.attrs.raw)
    const raw = field === source ? source.value : field === alt ? fields?.setAlt(alt.value) : fields?.setPath(path.value)
    if (raw == null || current.attrs.raw === raw) return
    const tr = view.state.tr
    if (lastField !== field) closeHistory(tr)
    lastField = field
    view.dispatch(tr.setNodeMarkup(pos,undefined,{...current.attrs,raw},current.marks))
  }
  function field(tagName, cls, title) {
    const input = element(tagName,cls)
    input.spellcheck = false
    input.setAttribute('aria-label',title)
    input.addEventListener('input',event => { if (!event.isComposing) commit(input) })
    input.addEventListener('compositionend',() => commit(input))
    input.addEventListener('keydown',event => {
      if (event.isComposing) return
      if (event.key === 'Escape') { event.preventDefault(); close(); toggle.focus(); return }
      if (!(event.ctrlKey || event.metaKey) || !editor.isEditable) return
      const key = event.key.toLowerCase()
      if (key !== 'z' && key !== 'y') return
      event.preventDefault()
      if (key === 'y' || event.shiftKey) editor.commands.redo()
      else editor.commands.undo()
    })
    return input
  }
  function close() {
    panel?.remove()
    panel = source = path = alt = imageForm = lastField = null
    dom.classList.remove('editing')
    updateLabel()
  }
  function open() {
    if (panel) return
    panel = element(tag,'hybrid-panel')
    if (kind === 'image') {
      imageForm = element(tag,'hybrid-image-form')
      path = field('input','hybrid-image-path','图片地址')
      alt = field('input','hybrid-image-alt','图片描述')
      for (const [name,input] of [['图片地址',path],['图片描述',alt]]) {
        const wrapper = element('label','',name)
        wrapper.append(input)
        imageForm.append(wrapper)
      }
      panel.append(imageForm)
    }
    source = field('textarea','hybrid-source',`${label}源码`)
    source.rows = Math.min(12,Math.max(inline ? 2 : 3,current.attrs.raw.split('\n').length))
    panel.append(source)
    dom.append(panel)
    dom.classList.add('editing')
    syncFields()
    updateLabel()
    const focus = imageForm && !imageForm.hidden ? path : source
    focus.focus({preventScroll:true})
    focus.scrollIntoView({block:'nearest'})
  }
  toggle.addEventListener('click',() => panel ? close() : open())
  body.addEventListener('dblclick',open)
  const observer = new MutationObserver(updateLabel)
  observer.observe(view.dom,{attributes:true,attributeFilter:['contenteditable']})
  updateLabel()
  renderPreview()
  return {
    dom,
    update(next) {
      if (next.type !== current.type || next.attrs.kind !== kind) return false
      const changed = next.attrs.raw !== current.attrs.raw
      current = next
      if (changed) {
        syncFields()
        renderPreview(kind === 'mermaid' ? 350 : kind === 'image' ? 200 : 60)
      }
      return true
    },
    stopEvent(event) { return !!event.target.closest('.hybrid-panel,.hybrid-controls') },
    ignoreMutation() { return true },
    destroy() { destroyed = true; clearTimeout(timeout); observer.disconnect() }
  }
}

function extension(name,inline) {
  return Node.create({
    name, inline, group:inline ? 'inline' : 'block', atom:true, selectable:true,
    addAttributes() { return { raw:{default:''}, kind:{default:'raw'} } },
    renderHTML({node}) { return [inline ? 'span' : 'div',{'data-hybrid-kind':node.attrs.kind},node.attrs.raw] },
    renderText({node}) { return node.attrs.raw },
    renderMarkdown(node) { return node.attrs.raw },
    addNodeView() { return nodeView }
  })
}

export const hybridNodes = [extension('rawBlock',false),extension('rawInline',true)]
