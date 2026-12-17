<script setup>
import { nextTick, onMounted, ref, watch } from 'vue'
import { Search, X } from 'lucide-vue-next'
import { link, request } from './library.js'

const props = defineProps({ semantic: Boolean })
const emit = defineEmits(['close'])
const field = ref(), query = ref(''), mode = ref('search'), results = ref([]), state = ref('')
let openWhenReady = false
onMounted(() => field.value.focus())
watch(() => props.semantic, available => { if (!available) mode.value='search' })
watch([query, mode], ([q, method], _, cleanup) => {
  openWhenReady = false
  results.value = []
  state.value = ''
  if (!q.trim()) return
  const controller = new AbortController()
  state.value = '正在查找…'
  const timer = setTimeout(async () => {
    try {
      const data = await (await request(`/api/${method}?q=${encodeURIComponent(q.trim())}`, controller.signal)).json()
      if (controller.signal.aborted) return
      results.value = data
      state.value = data.length ? '' : '没有找到匹配的文档'
      if (openWhenReady && data.length) {
        await nextTick()
        if (!controller.signal.aborted) document.querySelector('.results a')?.click()
      }
    } catch (error) { if (!controller.signal.aborted) state.value = error.message }
  }, 210)
  cleanup(() => { clearTimeout(timer); controller.abort() })
})
function split(value) {
  const q = query.value.trim().replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
  return q ? value.split(new RegExp(`(${q})`, 'ig')) : [value]
}
function enter(e) {
  if (e.isComposing) return
  if (results.value.length) document.querySelector('.results a')?.click()
  else openWhenReady = true
}
</script>

<template>
  <div class="shade" @click.self="emit('close')">
    <section class="finder" role="dialog" aria-label="搜索文档">
      <div class="field"><Search :size="20"/><input ref="field" v-model="query" placeholder="搜索当前知识库" @keydown.enter="enter"/><button aria-label="关闭搜索" @click="emit('close')"><X :size="18"/></button></div>
      <div v-if="semantic" class="modes">
        <button :class="{active:mode==='search'}" @click="mode='search'">全文搜索</button>
        <button :class="{active:mode==='semantic'}" @click="mode='semantic'">语义搜索</button>
      </div>
      <div class="results">
        <p v-if="state">{{state}}</p>
        <a v-for="(result,i) in results" :key="i" :href="link(result.id,result.anchor)" @click="emit('close')">
          <strong><span v-for="(s,n) in split(result.title)" :key="n" :class="{hit:n%2}">{{s}}</span></strong>
          <div><span v-for="(s,n) in split(result.snippet || '')" :key="n" :class="{hit:n%2}">{{s}}</span></div>
        </a>
      </div>
      <footer>Enter 打开第一条结果　 ·　 Esc 关闭</footer>
    </section>
  </div>
</template>

<style scoped>
.finder { background:var(--bg); margin:11vh auto; max-width:min(640px,94vw); border:1px solid var(--line); border-radius:16px; box-shadow:var(--shadow); overflow:hidden }
.field,.modes { display:flex; align-items:center; gap:12px; padding:16px; color:var(--accent) }
.field input { border:0; outline:none; font-size:17px; width:100%; background:transparent; color:var(--ink) }
.modes { padding:0 16px 8px; font-size:13px; color:var(--muted) }
.modes .active { color:var(--accent); font-weight:600 }
.results { max-height:55dvh; overflow:auto; padding:0 8px }
.results a { display:block; padding:12px; border-radius:10px; overflow-wrap:anywhere }
.results a:hover,.results a:focus,.finder:has(input:focus) .results a:first-child { background:var(--soft) }
.results div,p,footer { margin-top:4px; font-size:13px; color:var(--muted) }
.hit { background:var(--tint); color:var(--accent) }
footer { border-top:1px solid var(--line); padding:12px 18px }
</style>
