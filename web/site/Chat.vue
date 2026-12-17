<script setup>
import { computed, ref, onUnmounted, nextTick, watch } from 'vue'
import { Sparkles, X, Send, Square, Trash2, Plus, History } from 'lucide-vue-next'
import { link, load, save } from './library.js'
import { render, diagrams } from './markdown.js'

const props = defineProps({ library: Object, page: Object, dark: Boolean })
const key = 'zhiyu:chat:' + props.library.id
const sessions = ref(load(key, []))
const index = ref(0), open = ref(false), listing = ref(false), busy = ref(false)
const model = ref(props.library.models?.[0] || '')
watch(() => props.library.models, (models, previous) => {
  if (models[0] !== previous[0] || !models.includes(model.value)) model.value = models[0] || ''
})
const prompt = ref(''), error = ref(''), feed = ref(null), input = ref(null)
const messages = computed(() => sessions.value[index.value] || [])
let controller
onUnmounted(() => controller?.abort())
function persist() { if (!save(key, sessions.value)) error.value = '浏览器未能保存会话，请检查本地存储空间。' }
function select(i) {
  listing.value = false
  error.value = ''
  index.value = i
  nextTick(() => {
    input.value?.focus()
    if (feed.value) { feed.value.scrollTop = feed.value.scrollHeight; diagrams(feed.value, props.dark) }
  })
}
function remove(i) {
  sessions.value.splice(i, 1)
  index.value = 0
  persist()
}
function enter(event) {
  if (event.shiftKey || event.isComposing) return
  event.preventDefault()
  send()
}
async function send() {
  const content = prompt.value.trim()
  if (!content || busy.value) return
  if (!sessions.value[index.value]) { sessions.value.unshift([]); index.value = 0 }
  const history = messages.value
  history.push({ role:'user', content })
  const body = JSON.stringify({ docId:props.page?.id || '', model:model.value,
    messages:history.filter(m => m.content).map(({role,content}) => ({ role, content })) })
  history.push({ role:'assistant', content:'', sources:[] })
  const answer = history.at(-1)
  prompt.value = error.value = ''
  busy.value = true
  controller = new AbortController()
  function update(line) {
    if (!line.trim()) return
    const item = JSON.parse(line)
    if (item.error) throw new Error(item.error)
    if (item.text) answer.content += item.text
    if (item.sources) answer.sources = item.sources
    nextTick(() => { if (feed.value) feed.value.scrollTop = feed.value.scrollHeight })
  }
  try {
    const response = await fetch('/api/chat', { method:'POST', headers:{'Content-Type':'application/json'}, body, signal:controller.signal })
    if (!response.ok) throw new Error((await response.text()).slice(0, 300) || '问答服务暂不可用')
    const reader = response.body.pipeThrough(new TextDecoderStream()).getReader()
    let rest = ''
    for (;;) {
      const { value, done } = await reader.read()
      if (done) break
      const lines = (rest + value).split('\n')
      rest = lines.pop()
      lines.forEach(update)
    }
    update(rest)
    if (!answer.content) error.value = '模型没有返回回答'
  } catch (e) { error.value = e.name === 'AbortError' ? '已停止生成' : e.message }
  finally {
    busy.value = false
    if (!answer.content) history.pop()
    persist()
    await nextTick()
    if (feed.value) diagrams(feed.value, props.dark)
  }
}
</script>

<template>
  <button v-if="!open" class="ask" aria-label="AI 问答" @click="open=true; select(index)"><Sparkles :size="21"/> 问 AI</button>
  <section v-else class="chat" aria-label="知识库问答">
    <div class="toolbar"><Sparkles :size="17"/><strong>知识库问答</strong>
      <button title="新对话" :disabled="busy" @click="select(-1)"><Plus :size="18"/></button>
      <button title="历史会话" :disabled="busy" @click="listing ? select(index) : listing=true"><History :size="18"/></button>
      <button title="关闭问答" @click="open=false"><X :size="18"/></button>
    </div>
    <div v-if="listing" class="feed">
      <p v-if="!sessions.length">暂无会话</p>
      <div v-for="(session,i) in sessions" :key="i" class="session">
        <button @click="select(i)">{{session[0]?.content}}</button><button title="删除会话" @click="remove(i)"><Trash2 :size="15"/></button>
      </div>
    </div>
    <template v-else>
      <div ref="feed" class="feed">
        <p v-if="!messages.length">{{page ? `正在阅读《${page.title}》` : library.name}}，想了解什么？</p>
        <div v-for="(item,i) in messages" :key="i" :class="item.role">
          <template v-if="item.role==='user'">{{item.content}}</template>
          <template v-else>
            <div v-if="item.content" v-memo="[item.content]" class="markdown" v-html="render(item.content).html"></div><p v-else>正在查找相关资料…</p>
            <a v-for="(source,n) in item.sources" :key="n" :href="link(source.id,source.anchor)" @click="open=false">[{{n+1}}] {{source.title}}</a>
          </template>
        </div>
        <p v-if="error" role="alert">{{error}}</p>
      </div>
      <div class="compose">
        <textarea ref="input" v-model="prompt" rows="2" placeholder="向当前知识库提问…" @keydown.enter="enter"></textarea>
        <div><select v-if="library.models.length" v-model="model" aria-label="选择模型" :disabled="busy"><option v-for="entry in library.models" :key="entry">{{entry}}</option></select>
          <button v-if="busy" aria-label="停止生成" @click="controller.abort()"><Square :size="16"/></button>
          <button v-else aria-label="发送" :disabled="!prompt.trim()" @click="send"><Send :size="17"/></button>
        </div>
      </div>
    </template>
  </section>
</template>

<style scoped>
.chat,.ask { position:fixed; bottom:22px; right:22px; z-index:19; box-shadow:var(--shadow); display:flex }
.ask { align-items:center; gap:7px; background:var(--accent); color:var(--bg); font-weight:600; padding:13px 17px; border-radius:30px }
.chat { width:min(420px,96vw); height:min(680px,88dvh); border:1px solid var(--line); border-radius:20px; background:var(--bg); flex-direction:column; overflow:hidden }
.toolbar,.session,.compose div { display:flex; align-items:center; gap:12px }
.toolbar { border-bottom:1px solid var(--line); padding:17px }
.toolbar strong { flex:1 }
.chat button { display:flex; padding:4px }
.chat button:hover,.assistant a { color:var(--accent) }
.chat button:disabled { opacity:.4 }
.feed { flex:1; overflow:auto; padding:16px; overflow-wrap:anywhere; font-size:14px }
.feed p { color:var(--muted) }
.session button:first-child { flex:1; white-space:nowrap; text-overflow:ellipsis; overflow:hidden; display:block; text-align:left; padding-block:12px }
.user { white-space:pre-wrap; background:var(--tint); width:fit-content; margin-left:auto; max-width:91%; padding:10px 14px; border-radius:14px 14px 3px 14px }
.assistant { margin:14px 0 24px }
.assistant a { display:block; font-size:13px; margin-top:6px }
.compose { margin:12px; padding:12px; border:1px solid var(--line); border-radius:14px; background:var(--soft) }
.compose div { justify-content:space-between }
.compose textarea,select { outline:none; border:0; background:transparent; color:inherit; resize:none; width:100% }
.compose select { max-width:80%; font-size:12px }
.compose button { background:var(--accent); color:var(--bg); border-radius:9px; padding:9px; margin-left:auto }
.compose button:hover { color:white }
@media(max-width:600px){.chat { right:2vw; bottom:2vw }.ask { right:12px; bottom:12px }}
</style>
