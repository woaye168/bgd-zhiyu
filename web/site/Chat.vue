<script setup>
import { computed, ref, onMounted, onUnmounted, nextTick, watch } from 'vue'
import { X, ArrowUp, ArrowDown, Square, Trash2, Plus, History, Check, ChevronDown, Download, Maximize, Minimize, MoveVertical, List, BookOpen } from 'lucide-vue-next'
import Astra from './Astra.vue'
import { load, save } from './library.js'
import { streamChat, exportMarkdown } from './chat.js'
import ChatMessage from './ChatMessage.vue'
import './chat.css'

const props = defineProps({ library:Object, page:Object, dark:Boolean })
const key = 'zhiyu:chat:' + props.library.id
const sessions = ref(load(key, []).filter(s => s.length))
const index = ref(0), open = ref(false), busy = ref(false), size = ref(''), popup = ref('')
const allowModel = computed(() => props.library.local !== false && !!props.library.models?.length)
const model = ref(allowModel.value ? load(key + ':model','') : '')
watch(() => props.library.models, (models, previous) => {
  if ((previous && models[0] !== previous[0]) || !models.includes(model.value)) model.value = models[0] || ''
}, { immediate:true })
watch(model, value => { if (allowModel.value) save(key + ':model', value) })
const draft = ref(''), warning = ref(''), elapsed = ref(0), confirm = ref(null)
const feed = ref(null), input = ref(null), thread = ref(null), following = ref(true)
const empty = []
const messages = computed(() => sessions.value[index.value] || empty)
const questions = computed(() => messages.value.flatMap((m,i) => m.role === 'user' ? [{i, text:m.content}] : []))
const paths = computed(() => new Map(props.library.docs.map(d => [d.id,d.path])))
const drafts = new WeakMap()
let controller, timer
const observer = new ResizeObserver(() => { if (following.value && busy.value) bottom() })
watch(thread, el => { observer.disconnect(); if (el) observer.observe(el) }, { flush:'post' })
function bottom() {
  following.value = true
  if (feed.value) feed.value.scrollTop = feed.value.scrollHeight
}
function onScroll() {
  const el = feed.value
  following.value = el.scrollHeight - el.clientHeight - el.scrollTop < 36
}
function jump(i) {
  popup.value = ''
  const target = thread.value.querySelector(`[data-pos="${i}"]`)
  feed.value.scrollTop += target.getBoundingClientRect().top - feed.value.getBoundingClientRect().top - 14
  onScroll()
}
function source(event) {
  if (event.ctrlKey || event.metaKey || event.shiftKey) return
  if (size.value === 'full') size.value = ''
  if (window.innerWidth <= 900) open.value = false
}
function toggle(name) { popup.value = popup.value === name ? '' : name }
function dismiss(event) {
  if (!event.target.closest('.chat .menu, .chat .dock, .chat .confirm')) popup.value = ''
}
function escape(e) {
  if (e.key !== 'Escape' || !open.value || document.querySelector('.viewer, .finder')) return
  if (confirm.value) confirm.value = null
  else if (popup.value) popup.value = ''
  else if (size.value) size.value = ''
  else open.value = false
}
onMounted(() => {
  document.addEventListener('pointerdown', dismiss)
  document.addEventListener('keydown', escape)
})
onUnmounted(() => {
  document.removeEventListener('pointerdown', dismiss)
  document.removeEventListener('keydown', escape)
  controller?.abort()
  clearInterval(timer)
  observer.disconnect()
})
function persist() {
  warning.value = save(key,sessions.value) ? '' : '本地存储空间不足，请导出会话后清理历史记录。'
}
function select(i) {
  if (draft.value) drafts.set(messages.value, draft.value)
  else drafts.delete(messages.value)
  index.value = i
  draft.value = drafts.get(messages.value) || ''
  popup.value = ''
  following.value = true
  nextTick(() => { bottom(); input.value?.focus({preventScroll:true}) })
}
function remove(i) {
  confirm.value = { text:'删除整段历史会话？', run() {
    drafts.delete(sessions.value[i])
    sessions.value.splice(i,1)
    if (index.value === i) { index.value = -1; draft.value = '' }
    else if (index.value > i) index.value--
    persist()
  } }
}
function change(i, mode) {
  const actions = { restore:'退回该问题到输入框并删除后续内容？', remove:'删除该问题及后续全部消息？', retry:'重试会替换该回答并移除后续消息，继续吗？' }
  confirm.value = { text:actions[mode], run() {
    const pos = mode === 'retry' ? i - 1 : i
    const question = messages.value[pos]
    if (!question || question.role !== 'user') return
    messages.value.splice(pos)
    if (!messages.value.length) { sessions.value.splice(index.value,1); index.value = -1 }
    if (mode === 'restore') draft.value = [question.content,draft.value].filter(Boolean).join('\n')
    persist()
    if (mode === 'retry') send(question.content, question.docId)
    else nextTick(() => { bottom(); input.value?.focus() })
  } }
}
function enter(event) {
  if (event.shiftKey || event.isComposing) return
  event.preventDefault()
  send()
}
async function send(retry, docId = props.page?.id || '') {
  const content = retry ?? draft.value.trim()
  if (!content || busy.value) return
  if (!retry) drafts.delete(messages.value)
  if (index.value !== 0 || !sessions.value[0]) {
    const existing = sessions.value[index.value] ? sessions.value.splice(index.value,1)[0] : []
    sessions.value.unshift(existing)
    index.value = 0
  }
  const history = messages.value
  history.push({ role:'user', content, docId })
  const body = { docId, model:allowModel.value ? model.value : undefined,
    messages:history.filter(m => m.content?.trim()).map(({role,content}) => ({ role, content })) }
  history.push({ role:'assistant', content:'', sources:[], tools:[], stage:'正在连接', model:body.model })
  const answer = history.at(-1)
  if (!retry) draft.value = ''
  popup.value = ''
  busy.value = true
  nextTick(bottom)
  const start = Date.now()
  elapsed.value = 0
  timer = setInterval(() => elapsed.value = Math.floor((Date.now()-start)/1000), 1000)
  controller = new AbortController()
  // Coalesce token bursts. Flush immediately on stop/EOF even in background tabs.
  let pending = '', frame = 0
  function flush() { answer.content += pending; pending = ''; frame = 0 }
  function update(item) {
    if (item.stage) answer.stage = item.stage
    if (item.tool) {
      const { id,name,status,summary,elapsedMs } = item.tool
      const tool = answer.tools.find(t => t.id === id)
      if (tool) Object.assign(tool,{name,status,summary,elapsedMs})
      else answer.tools.push({id,name,status,summary,elapsedMs})
    }
    if (item.text) {
      answer.stage = '正在生成回答'
      pending += item.text
      if (!frame) frame = setTimeout(flush, answer.content ? 50 : 0)
    }
    if (item.sources) { clearTimeout(frame); flush(); answer.sources = item.sources }
    if (item.metrics) answer.metrics = item.metrics
  }
  try { await streamChat(body, controller.signal, update) }
  catch (e) { answer.error = controller.signal.aborted ? '已停止生成' : e.message }
  finally {
    clearTimeout(frame)
    flush()
    clearInterval(timer)
    if (!answer.content.trim() && !answer.error) answer.error = '模型没有返回回答，请重试。'
    answer.elapsed = Math.floor((Date.now()-start)/1000)
    delete answer.stage
    busy.value = false
    persist()
    if (following.value) nextTick(bottom)
  }
}
</script>

<template>
  <button v-if="!open" class="ask" title="星澜 Astra" @click="open=true; select(index)"><Astra/>问星澜</button>
  <section v-else class="chat" :class="size" aria-label="星澜问答">
    <div class="toolbar">
      <div class="menu models">
        <button v-if="allowModel" title="选择模型" :aria-expanded="popup==='models'" :disabled="busy" @click="toggle('models')"><Astra/><span><strong>星澜</strong><b :title="model">{{model}}</b></span><ChevronDown :size="14"/></button>
        <div v-else class="fixed-model"><Astra/><span><strong>星澜</strong><b>默认模型</b></span></div>
        <div v-if="allowModel && popup==='models'" class="popover">
          <button v-for="entry in library.models" :key="entry" :class="{selected:model===entry}" @click="model=entry;popup=''">{{entry}}<Check v-if="model===entry" :size="15"/></button>
        </div>
      </div>
      <button title="新对话" :disabled="busy" @click="select(-1)"><Plus/></button>
      <div class="menu">
        <button title="历史会话" :aria-expanded="popup==='history'" :disabled="busy" @click="toggle('history')"><History/></button>
        <div v-if="popup==='history'" class="popover history">
          <strong>{{sessions.length ? '历史会话' : '暂无历史会话'}}</strong>
          <div v-for="(session,i) in sessions" :key="i" class="session" :class="{selected:i===index}">
            <button :title="session[0]?.content" @click="select(i)">{{session[0]?.content}}</button>
            <button title="删除会话" @click="remove(i)"><Trash2 :size="14"/></button>
          </div>
        </div>
      </div>
      <button title="导出 Markdown" :disabled="busy || !messages.length" @click="exportMarkdown(library.name,messages)"><Download/></button>
      <button class="resize" :title="size==='tall'?'还原浮窗':'拉高窗口'" @click="size=size==='tall'?'':'tall'"><MoveVertical/></button>
      <button class="resize" :title="size==='full'?'还原浮窗':'全屏'" @click="size=size==='full'?'':'full'"><Minimize v-if="size==='full'"/><Maximize v-else/></button>
      <button title="关闭问答" @click="open=false; popup='' "><X/></button>
    </div>
    <div class="conversation">
      <div v-if="questions.length>1" class="dock" @pointerenter="e=>{if(e.pointerType==='mouse')popup='dock'}" @pointerleave="e=>{if(e.pointerType==='mouse' && popup==='dock')popup=''}">
        <button title="问题导航" :aria-expanded="popup==='dock'" @click="($event.pointerType === 'mouse') ? popup='dock' : toggle('dock')">
          <List v-if="questions.length>18" :size="16"/><template v-else><i v-for="q in questions" :key="q.i"></i></template>
        </button>
        <div v-if="popup==='dock'" class="popover">
          <button v-for="(q,n) in questions" :key="q.i" @click="jump(q.i)"><b>{{n+1}}</b><span>{{q.text}}</span></button>
        </div>
      </div>
      <div ref="feed" class="feed" @scroll="onScroll">
        <div v-if="!messages.length" class="empty">
          <Astra/><strong>你好，我是星澜</strong>
          <span>{{page ? `正在阅读《${page.title}》` : library.name}}</span>
          <button v-if="page" @click="draft='请概括当前文档的关键内容。';input.focus()">概括当前文档</button>
        </div>
        <div ref="thread" class="thread" :key="index">
          <ChatMessage v-for="(item,i) in messages" :key="i" :data-pos="i" :item="item" :paths="paths" :dark="dark"
            :busy="busy" :active="busy && i===messages.length-1" :elapsed="i===messages.length-1 ? elapsed : 0"
            @remove="change(i,'remove')" @restore="change(i,'restore')" @retry="change(i,'retry')" @source="source"/>
        </div>
      </div>
      <button v-if="!following" class="bottom" title="回到最新消息" @click="bottom"><ArrowDown :size="17"/></button>
    </div>
    <div v-if="warning" role="alert">{{warning}}</div>
    <div class="compose">
      <textarea ref="input" v-model="draft" rows="2" placeholder="向星澜提问…" @keydown.enter="enter"></textarea>
      <div>
        <BookOpen :size="14"/><span :title="page?.path">{{page?.title || library.name}}</span>
        <button v-if="busy" aria-label="停止生成" @click="controller.abort()"><Square :size="14" fill="currentColor"/></button>
        <button v-else aria-label="发送" :disabled="!draft.trim()" @click="send()"><ArrowUp :size="18"/></button>
      </div>
    </div>
    <div v-if="confirm" class="confirm" @click.self="confirm=null">
      <div role="alertdialog" aria-modal="true"><p>{{confirm.text}}</p><button @click="confirm=null">取消</button><button @click="confirm.run();confirm=null">确认</button></div>
    </div>
  </section>
</template>
