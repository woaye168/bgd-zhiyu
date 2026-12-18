<script setup>
import { computed, nextTick, onMounted, onUnmounted, ref, shallowRef, watch } from 'vue'
import { EditorContent } from '@tiptap/vue-3'
import { AlertTriangle, Check, CodeXml, FilePenLine, LockKeyhole, Save, X } from 'lucide-vue-next'
import { request } from '../manager/bridge.js'
import { compareLines, ending, lf, sourceReason, visualDocument } from './markdown.js'
import Toolbar from './Toolbar.vue'
import { taskEnter } from './source.js'
import { capture, restore, gutter, jumpToLine } from './position.js'

const base = shallowRef(null), external = shallowRef(null), editor = shallowRef(null)
const draft = ref(''), error = ref(''), hint = ref(''), notice = ref(''), saving = ref(false)
const area = ref(), source = ref(), compare = ref(), showing = ref(false)
const goto = ref(), line = ref(1), lineField = ref()
const lineCount = computed(()=>draft.value.split('\n').length)
const dirty = computed(() => !!base.value && draft.value !== lf(base.value.text))
const readOnly = computed(() => !!(external.value || base.value)?.readOnly)
const wordCount = computed(() => draft.value.replace(/\s/g,'').length.toLocaleString('zh-CN'))
const changes = computed(() => showing.value && external.value ? compareLines(lf(external.value.text),draft.value) : [])
let requestId = 0, pendingChange = false, notifyTimer

watch(dirty, value => {
  window.zhiyuDirty=value
  request('dirty',{value}).catch(()=>{})
}, {immediate:true,flush:'sync'})
watch(readOnly, value => editor.value?.setEditable(!value,false))
watch(source, (el,old,onCleanup)=>{ if(el) onCleanup(gutter(el)) },{flush:'post'})

function viewport() { return {editor:editor.value,area:area.value,source:source.value,text:draft.value} }
let modeGeneration=0
async function returnTo(position) {
  const generation=++modeGeneration
  await nextTick()
  if (generation===modeGeneration && position && area.value) restore(position,viewport())
}
function switchMode(toVisual) {
  if (toVisual===!!editor.value) return
  const position=capture(viewport())
  if (toVisual) visual()
  else raw()
  returnTo(position)
}
function showLine() {
  if(!base.value || document.querySelector('dialog[open]')) return
  line.value=source.value ? draft.value.slice(0,source.value.selectionStart).split('\n').length : 1
  goto.value.showModal()
  lineField.value.select()
}
async function navigateLine() {
  const target=Number(line.value)
  if(!Number.isInteger(target) || target<1) return
  goto.value.close()
  ++modeGeneration
  if(editor.value) raw()
  await nextTick()
  if(source.value) jumpToLine(source.value,target)
}

function message(text) {
  notice.value = text
  clearTimeout(notifyTimer)
  notifyTimer = setTimeout(() => notice.value='', 4000)
}

function visual() {
  hint.value = sourceReason(draft.value)
  if (hint.value) return
  try {
    editor.value = visualDocument(draft.value,!readOnly.value,text => { draft.value=text })
  } catch { editor.value=null }
  if (!editor.value) hint.value = '可视化编辑会改变原有格式，已保留 Markdown 源码'
}

function raw() {
  editor.value?.destroy()
  editor.value = null
}

function load(doc, reload=false) {
  const keepVisual = !base.value || !!editor.value || !!hint.value
  const position = base.value ? capture(viewport()) : null
  raw()
  base.value = doc
  external.value = null
  draft.value = lf(doc.text)
  error.value = ''
  hint.value = ''
  if (keepVisual) visual()
  returnTo(position)
  if (reload) message('已加载磁盘上的最新版本')
}

async function refresh() {
  if (saving.value) { pendingChange=true; return }
  const id = ++requestId
  try {
    const doc = await request('read')
    if (id !== requestId) return
    error.value=''
    if (base.value?.version === doc.version) {
      if (external.value) compare.value?.close()
      base.value = doc
      external.value = null
    } else if (!dirty.value) load(doc,!!base.value)
    else if (lf(doc.text) === draft.value) {
      compare.value?.close()
      base.value=doc
      external.value=null
    } else external.value = doc
  } catch (e) { if (id === requestId) error.value=e.message }
}

function differences() {
  showing.value=true
  compare.value.showModal()
}

function reload() {
  compare.value.close()
  load(external.value,true)
}

async function save(overwrite=false) {
  if (saving.value || !dirty.value || readOnly.value) return
  if (external.value && !overwrite) { differences(); return }
  const disk = overwrite ? external.value : base.value
  const submitted = draft.value
  const text = submitted.replace(/\n/g,ending(disk.text))
  compare.value?.close()
  requestId++
  saving.value = true
  error.value = ''
  try {
    const result = await request('save',{version:disk.version,text})
    if (result.conflict) {
      external.value = result.current
      differences()
      return
    }
    // Keep edits made while the native save request was in flight.
    base.value = result
    external.value = null
    message(draft.value===submitted ? '已保存' : '上一版本已保存，当前还有新修改')
  } catch(e) { error.value=e.message }
  finally {
    saving.value = false
    if (pendingChange) {pendingChange=false; refresh()}
  }
}

function shortcut(e) {
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase()==='g' && !e.isComposing) {
    e.preventDefault()
    showLine()
    return
  }
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase()==='s') {
    e.preventDefault()
    if (!document.querySelector('dialog[open]') && !e.isComposing) save()
  }
}
function onMessage({data}) { if (data?.type==='changed') refresh() }
onMounted(() => {
  window.chrome?.webview?.addEventListener('message',onMessage)
  window.addEventListener('keydown',shortcut,true)
  refresh()
})
onUnmounted(() => {
  clearTimeout(notifyTimer)
  window.chrome?.webview?.removeEventListener('message',onMessage)
  window.removeEventListener('keydown',shortcut,true)
  raw()
})
</script>

<template>
  <header>
    <span class="brand"><FilePenLine :size="18"/></span>
    <strong class="filename" :title="base?.name">{{base?.name || '知屿编辑器'}}</strong>
    <span v-if="dirty" class="dot" title="尚未保存"></span>
    <div class="switch" v-if="base" @mousedown.prevent>
      <button :class="{active:editor}" @click="switchMode(true)"><FilePenLine/>所见即所得</button>
      <button :class="{active:!editor}" @click="switchMode(false)"><CodeXml/>源码</button>
    </div>
    <button class="primary" :disabled="!dirty || saving || readOnly" @click="save()" title="保存 (Ctrl+S)"><Save/>{{saving?'保存中…':'保存'}}</button>
  </header>
  <Toolbar v-if="base" :editor="editor" :source="source" :disabled="readOnly"/>
  <section class="notice" v-if="hint && !editor">{{hint}}</section>
  <section class="notice" v-if="readOnly"><LockKeyhole/>文件为只读，请在 Windows 中解除只读后重试。<button @click="refresh">重新检查</button></section>
  <section class="notice warn" role="alert" v-if="error"><AlertTriangle/>{{error}}<span v-if="dirty">当前修改已保留。</span><button @click="refresh">重新检查</button></section>
  <section class="notice warn" role="alert" v-if="external"><AlertTriangle/>外部程序已修改文件，当前编辑内容已保留。<button @click="differences">查看差异</button></section>
  <main ref="area" @dragover.prevent @drop.prevent>
    <EditorContent v-if="editor" :editor="editor" class="paper" @click.capture="$event.target.closest('a') && $event.preventDefault()"/>
    <textarea v-else-if="base" ref="source" aria-label="Markdown 源码" v-model="draft" :readonly="readOnly" spellcheck="false" @keydown.enter.exact="taskEnter"></textarea>
    <div v-else-if="!error" class="waiting">正在读取文档…</div>
  </main>
  <footer v-if="base">
    <span>{{readOnly?'只读':dirty?'已修改':'已保存'}}</span><span>{{wordCount}} 字符</span>
    <span class="toast" role="status" v-if="notice"><Check/>{{notice}}</span>
    <span class="spacer"></span><button class="goto" title="跳转到源码行 (Ctrl+G)" @click="showLine">Ctrl + G 跳行</button><span>Ctrl + S 保存</span>
  </footer>
  <dialog ref="goto" class="jump-dialog" aria-label="跳转到源码行">
    <form @submit.prevent="navigateLine">
      <div class="dialog-title"><strong>跳转到源码行</strong><button type="button" aria-label="关闭" @click="goto.close()"><X/></button></div>
      <label>行号（1 – {{lineCount}}）<input id="goto-line" ref="lineField" v-model="line" type="number" min="1" :max="lineCount" required autofocus/></label>
      <div class="actions"><button type="button" @click="goto.close()">取消</button><button class="primary">跳转</button></div>
    </form>
  </dialog>
  <dialog class="conflict" ref="compare" @close="showing=false" aria-label="文件冲突">
    <div class="dialog-title"><strong>文件已发生变化</strong><button aria-label="关闭" @click="compare.close()"><X/></button></div>
    <p>重新加载将放弃当前修改。仍然覆盖将用当前内容替换磁盘版本。</p>
    <div class="legend"><span class="removed">− 磁盘版本</span><span class="added">＋ 当前编辑</span></div>
    <pre v-if="changes" class="diff"><span v-for="(part,i) in changes" :key="i" :class="part.kind">{{part.value}}</span></pre>
    <div v-else class="split"><pre>{{external?.text}}</pre><pre>{{draft}}</pre></div>
    <div class="actions">
      <button class="bordered" @click="reload">重新加载</button><span class="spacer"></span>
      <button class="bordered danger" :disabled="readOnly || !!error" @click="save(true)">仍然覆盖</button>
      <button class="primary" autofocus @click="compare.close()">取消</button>
    </div>
  </dialog>
</template>
