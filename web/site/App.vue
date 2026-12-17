<script setup>
import { computed, ref, shallowRef, onMounted, onUnmounted, nextTick, watch } from 'vue'
import { BookOpen, Search, Moon, Sun, Menu, Folder, House, ChevronRight, ArrowRight, List, ArrowLeft } from 'lucide-vue-next'
import Papa from 'papaparse'
import { load, save, first, tree, request, link, decode } from './library.js'
import { render, diagrams, copy } from './markdown.js'
import NavNode from './NavNode.vue'
import SearchDialog from './Search.vue'
import Chat from './Chat.vue'
import Viewer from './Viewer.vue'
import Workbook from './Workbook.vue'
import PlainText from './PlainText.vue'

const library = shallowRef(null)
const toc = computed(() => library.value ? tree(library.value) : null)
const id = ref(''), anchor = ref('')
const page = computed(() => library.value?.docs.find(d => d.id === id.value))
const format = computed(() => page.value?.path.split('.').pop().toLowerCase())
const hash = ref(''), plain = ref(null)
const parents = computed(() => toc.value?.ancestry.get(id.value) || [])
const current = computed(() => toc.value?.ordered.indexOf(page.value) ?? -1)
const prev = computed(() => toc.value?.ordered[current.value-1])
const next = computed(() => toc.value?.ordered[current.value+1])
const rows = shallowRef(null), max = ref(200), content = shallowRef(null), article = ref(null)
const dark = ref(load('zhiyu:dark', matchMedia('(prefers-color-scheme: dark)').matches))
const menu = ref(''), finder = ref(false), error = ref(''), offline = ref(false), media = shallowRef(null)
let polling, controller

watch(dark, async () => {
  document.documentElement.classList.toggle('dark', dark.value)
  save('zhiyu:dark', dark.value)
  await nextTick()
  if (article.value) diagrams(article.value, dark.value)
}, { immediate: true })

function scroll() {
  let active = ''
  for (const heading of content.value?.headings || []) {
    const node = document.getElementById(heading.id)
    if (!node || node.getBoundingClientRect().top > 105) break
    active = heading.id
  }
  anchor.value = active
}
async function navigate(refresh = false) {
  if (!library.value) return
  const target = new URLSearchParams(location.search).get('doc') || library.value.home || ''
  hash.value = decode(location.hash.slice(1))
  const same = id.value === target
  menu.value = ''
  if (refresh === true || !same) {
    controller?.abort()
    controller = new AbortController()
    const { signal } = controller
    id.value = target
    error.value = ''
    if (!same) { content.value = rows.value = plain.value = null; max.value = 200 }
    document.title = (page.value ? `${page.value.title} · ` : '') + library.value.name
    if (target && !page.value) { content.value = rows.value = null; error.value = '找不到这篇文档，可能已移除或重命名。'; return }
    if (page.value?.error) { error.value = page.value.error; content.value = rows.value = plain.value = null; return }
    if (page.value && format.value !== 'xlsx') {
      try {
        const text = await (await request('/api/doc?id=' + encodeURIComponent(target), signal)).text()
        if (signal.aborted) return
        if (format.value === 'csv') rows.value = Papa.parse(text, { skipEmptyLines:true }).data
        else if (format.value === 'txt') plain.value = text
        else content.value = render(text, page.value, toc.value.paths)
      } catch (e) { if (!signal.aborted) error.value = e.message; return }
    }
  }
  await nextTick()
  if (article.value && (!same || refresh === true)) diagrams(article.value, dark.value)
  if (!same || refresh !== true) {
    const heading = content.value?.headings.find(h => h.id === hash.value) || content.value?.headings.find(h => h.slug === hash.value || h.title === hash.value)
    if (heading && hash.value) document.getElementById(heading.id)?.scrollIntoView()
    else if (format.value === 'txt' && /^t-\d+$/.test(hash.value)) document.getElementById(hash.value)?.scrollIntoView({block:'center'})
    else if (format.value !== 'xlsx' || !same) window.scrollTo(0, 0)
  }
  scroll()
  if (!same || refresh === true) document.querySelector('.row.chosen')?.scrollIntoView({block:'nearest'})
}
async function poll() {
  try {
    if (!library.value || offline.value || (await (await request('/api/revision')).json()) !== library.value.revision) {
      library.value = await (await request('/api/library')).json()
      await navigate(true)
    }
    offline.value = false
  } catch { offline.value = true }
  polling = setTimeout(poll, 3500)
}
async function click(e) {
  const button = e.target.closest('.copy')
  if (button) {
    try { await copy(button.parentElement.querySelector('code').textContent); button.textContent = '已复制' }
    catch { button.textContent = '复制失败' }
    setTimeout(() => button.textContent = '复制', 1300)
    return
  }
  const a = e.target.closest('a[href]')
  if (!a) {
    const img = e.target.closest('.markdown img, .diagram svg')
    if (img) media.value = img
    return
  }
  if (a.target || a.origin !== location.origin || a.pathname !== '/' || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return
  e.preventDefault()
  if (location.href !== a.href) history.pushState(null, '', a.href)
  navigate()
}
function keyboard(e) {
  if (e.key === 'Escape') {
    if (media.value) media.value = null
    else if (finder.value) finder.value = false
    else menu.value = ''
  }
  if ((e.metaKey || e.ctrlKey) && e.key.toLowerCase() === 'k') {
    e.preventDefault()
    finder.value = !finder.value
  }
}
const handlers = { popstate:navigate, keydown:keyboard, scroll, click }
onMounted(() => {
  for (const [action,fn] of Object.entries(handlers)) window.addEventListener(action, fn)
  poll()
})
onUnmounted(() => {
  clearTimeout(polling)
  controller?.abort()
  for (const [action,fn] of Object.entries(handlers)) window.removeEventListener(action, fn)
})
</script>

<template>
  <header>
    <button class="mobile" aria-label="切换目录" @click="menu=menu==='nav'?'':'nav'"><Menu :size="21"/></button>
    <a href="/" class="brand"><BookOpen :size="23"/><span>{{library?.name || '知屿'}}</span></a>
    <button class="find" @click="finder=true"><Search :size="16"/><span>搜索文档</span><kbd>Ctrl K</kbd></button>
    <span v-if="offline" role="alert">连接中断，正在重试…</span>
    <button class="theme" aria-label="切换主题" @click="dark=!dark"><component :is="dark?Sun:Moon" :size="18"/></button>
    <button v-if="content?.headings.length" class="mobile" aria-label="本文目录" @click="menu=menu==='outline'?'':'outline'"><List :size="20"/></button>
  </header>
  <div v-if="menu" class="shade backdrop" @click="menu=''"></div>
  <div v-if="library" class="layout">
    <nav :class="{visible:menu==='nav'}">
      <a href="/" class="home" :class="{chosen:id===library.home}"><House :size="16"/>首页</a>
      <NavNode v-for="root in toc.roots" :key="root.id" :node="root" :current="id" :parents="parents" root/>
    </nav>
    <main>
      <p v-if="error" role="alert">{{error}}　<a href="/">返回首页</a></p>
      <section v-else-if="!page" class="welcome">
        <h1>{{library.name}}</h1>
        <p>{{toc.roots.length}} 个文档源　·　{{toc.ordered.length}} 篇文档</p>
        <h2>文档源</h2>
        <p v-if="!toc.roots.length">请在知屿管理端添加文档源。</p>
        <a v-for="root in toc.roots" :key="root.id" :href="first(root) ? link(first(root).id) : undefined">
          <Folder :size="21"/><b>{{root.name}}</b><small>{{root.count}} 篇</small><ArrowRight v-if="root.count" :size="16"/>
        </a>
      </section>
      <template v-else>
        <div class="crumbs"><a href="/">首页</a>
          <template v-for="(item,i) in parents" :key="i"><ChevronRight :size="13"/><a :href="link(first(item).id)">{{item.name}}</a></template>
          <ChevronRight :size="13"/><span :title="page.path">{{page.title}}</span>
        </div>
        <article v-if="content" ref="article" class="markdown" v-html="content.html"></article>
        <Workbook v-else-if="format==='xlsx'" :page="page" :hash="hash" :revision="library.revision"/>
        <PlainText v-else-if="plain!==null" :key="page.id" :page="page" :hash="hash" :text="plain"/>
        <template v-else-if="rows">
          <h1>{{page.title}}</h1>
          <div class="table-wrap csv"><table><tbody>
            <tr v-for="(row,i) in rows.slice(0,max)" :key="i"><component :is="i?'td':'th'" v-for="(cell,n) in row" :key="n">{{cell}}</component></tr>
          </tbody></table></div>
          <button v-if="rows.length>max" class="more" @click="max+=200">继续加载（已显示 {{max}} / {{rows.length}} 行）</button>
        </template>
        <p v-else>正在读取…</p>
        <div class="pages">
          <a v-if="prev" :href="link(prev.id)"><small><ArrowLeft :size="14"/>上一篇</small>{{prev.title}}</a>
          <a v-if="next" :href="link(next.id)" class="next"><small>下一篇<ArrowRight :size="14"/></small>{{next.title}}</a>
        </div>
      </template>
    </main>
    <aside v-if="page && !error && content?.headings.length" :class="{visible:menu==='outline'}">
      <strong>本文目录</strong>
      <a v-for="h in content.headings" :key="h.id" :class="{active:anchor===h.id}" :href="link(page.id,h.id)" :style="{paddingLeft:(h.level-1)*11+'px'}">{{h.title}}</a>
    </aside>
  </div>
  <SearchDialog v-if="finder" :semantic="library?.semantic" @close="finder=false"/>
  <Chat v-if="library?.ai" :key="library.id" :library="library" :page="page" :dark="dark"/>
  <Viewer v-if="media" :media="media" @close="media=null"/>
</template>
