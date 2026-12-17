<script setup>
import { computed, nextTick, onMounted, onUnmounted, ref, shallowRef, watch } from 'vue'
import {
  ArrowDown, ArrowLeft, ArrowUp, BookOpen, ChevronRight, Copy, Ellipsis, ExternalLink,
  File, FileCode2, FileSpreadsheet, FileText, Folder, FolderOpen, FolderSearch,
  NotebookPen, RefreshCw, Search, Sheet, SquareArrowOutUpRight
} from 'lucide-vue-next'
import { request } from './bridge.js'

const props = defineProps({library:Object,source:Object})
const emit = defineEmits(['back','notify','started'])
const path = ref(''), query = ref(''), filter = ref(''), selected = ref(null)
const single = ref(false), loading = ref(false), error = ref(''), acting = ref(false)
const entries = shallowRef([]), page = ref(0), total = ref(0), pageSize = ref(50)
const sort = ref('name'), reverse = ref(false), menu = shallowRef(null), popup = ref()
const formats = {md:FileCode2, csv:Sheet, txt:File, xlsx:FileSpreadsheet, docx:FileText}
const columns = [['name','名称'],['modified','修改时间'],['size','大小']]
const date = value => value ? value.slice(0,16).replaceAll('-','/').replace('T',' ') : '—'
const extension = item => item.name.split('.').pop().toLowerCase()
const crumbs = computed(() => {
  const parts = path.value.split('/').filter(Boolean)
  return [ {name:props.source.name,path:''}, ...parts.map((part,i)=>({name:part,path:parts.slice(0,i+1).join('/')})) ]
})
const pages = computed(()=>Math.ceil(total.value/pageSize.value))
const menuItems = computed(() => {
  const item = menu.value?.entry
  if (!item) return []
  if (item.folder) return [['folder',FolderOpen,'打开文件夹']]
  const actions = [
    ['read',BookOpen,'在站点阅读'],
    ['default',ExternalLink,'使用系统默认程序打开'],
    ['choose',SquareArrowOutUpRight,'打开方式…']
  ]
  if (item.plugin) actions.push(['plugin',NotebookPen,`用${item.plugin}打开`])
  actions.push(['reveal',FolderSearch,'在资源管理器中定位'],['copy',Copy,'复制绝对路径'])
  return actions
})

function size(bytes) {
  if (bytes < 1024) return `${bytes} B`
  const unit = bytes>=1024**3 ? 3 : bytes>=1024**2 ? 2 : 1
  return `${Number((bytes / 1024**unit).toFixed(1))} ${['B','KB','MB','GB'][unit]}`
}
function order(key) {
  reverse.value = sort.value===key ? !reverse.value : key!=='name'
  sort.value = key
}
function go(folder) {
  path.value = folder
  query.value = ''
  selected.value = null
  menu.value = null
}
function payload(relative) {
  return {id:props.library.id,sourceId:props.source.id,path:single.value ? '' : relative}
}

let timer, polling, token = 0
async function load(refresh = 'scan', requested = page.value) {
  clearTimeout(timer)
  const current = ++token
  loading.value = true
  try {
    const result = await request('files',{...payload(path.value),query:query.value.trim(),refresh,page:requested,
      filter:filter.value,sort:sort.value,reverse:reverse.value})
    if (current !== token) return
    error.value = ''
    if (result.unchanged) return
    entries.value = result.entries
    single.value = result.single
    total.value = result.total
    page.value = result.page
    pageSize.value = result.pageSize
  } catch (e) {
    if (current !== token) return
    error.value = e.message
    entries.value = []
    total.value = 0
  } finally {
    if (current === token) loading.value = false
  }
}
watch([path,query], ([folder,text],[prior])=>{
  token++
  clearTimeout(timer)
  menu.value = null
  selected.value = null
  entries.value = []
  total.value = page.value = 0
  error.value = ''
  loading.value = true
  if (text && folder===prior) timer = setTimeout(load,220)
  else load()
})
watch([filter,sort,reverse],()=>{selected.value=null; load('view',0)})
function autoRefresh() {
  if (props.library.autoRefresh && !document.hidden && !loading.value && !acting.value && !menu.value && !error.value) load('poll')
}
onMounted(()=>{
  load()
  polling = setInterval(autoRefresh,3000)
  document.addEventListener('pointerdown', outside)
  document.addEventListener('focusin', outside)
  window.addEventListener('resize',hideMenu)
  window.addEventListener('scroll',hideMenu,true)
})
onUnmounted(()=>{
  token++
  request('cancelFiles').catch(()=>{})
  clearInterval(polling)
  clearTimeout(timer)
  document.removeEventListener('pointerdown',outside)
  document.removeEventListener('focusin',outside)
  window.removeEventListener('resize',hideMenu)
  window.removeEventListener('scroll',hideMenu,true)
})

function hideMenu(event) {
  if (event?.target!==popup.value) menu.value=null
}
function outside(e) {
  if (!popup.value?.contains(e.target)) menu.value=null
}
function moveMenu(step) {
  const buttons = [...popup.value.querySelectorAll('button')]
  const next = (buttons.indexOf(document.activeElement)+step+buttons.length)%buttons.length
  buttons[next].focus()
}
async function showMenu(entry,event) {
  selected.value=entry.path
  const atCursor=event.type==='contextmenu' && (event.clientX || event.clientY)
  const rect=event.currentTarget.getBoundingClientRect()
  const x=atCursor ? event.clientX : rect.right
  const y=atCursor ? event.clientY : rect.bottom
  menu.value={entry}
  await nextTick()
  const el=popup.value
  if (!el) return
  const left=atCursor ? x : x-el.offsetWidth
  el.style.left = Math.max(8,Math.min(left,window.innerWidth-el.offsetWidth-8))+'px'
  el.style.top = Math.max(8,Math.min(y,window.innerHeight-el.offsetHeight-8))+'px'
  el.querySelector('button')?.focus({preventScroll:true})
}
async function act(verb,entry) {
  if (acting.value) return
  menu.value=null
  if (verb==='auto' && entry.folder) {go(entry.path); return}
  acting.value=true
  try {
    await request('fileAction',{...payload(entry?.path ?? path.value),verb})
    if (verb==='copy') emit('notify','已复制绝对路径')
    if (verb==='read') emit('started')
  } catch (e) {emit('notify',e.message,true)}
  finally {acting.value=false}
}
</script>

<template>
  <div class="browser" @keydown.esc="menu=null">
    <header class="row">
      <button class="icon" title="返回知识库" aria-label="返回知识库" @click="emit('back')"><ArrowLeft/></button>
      <h1 class="truncate" :title="source.name">{{source.name}}</h1>
      <span class="count">{{total}}</span>
      <div class="row end icons">
        <button class="icon" title="刷新文件列表" aria-label="刷新文件列表" :disabled="loading" @click="load()"><RefreshCw :class="{spin:loading&&!entries.length}"/></button>
        <button class="icon" title="打开文件夹" aria-label="打开文件夹" :disabled="acting" @click="act('folder')"><FolderOpen/></button>
      </div>
    </header>
    <div class="row crumbs" aria-label="当前位置">
      <button class="flat" :title="library.name" @click="emit('back')"><span class="truncate">{{library.name}}</span></button>
      <template v-for="crumb in crumbs" :key="crumb.path">
        <ChevronRight/>
        <button class="flat" :aria-current="crumb.path===path ? 'page' : undefined" :title="crumb.name" @click="go(crumb.path)"><span class="truncate">{{crumb.name}}</span></button>
      </template>
    </div>
    <div class="row toolbar">
      <div class="grow search"><Search/><input type="search" v-model="query" aria-label="搜索文件名" placeholder="搜索当前目录及子目录中的文件名" spellcheck="false"/></div>
      <select aria-label="筛选文件类型" v-model="filter">
        <option value="">全部类型</option>
        <option v-for="(_,ext) in formats" :key="ext" :value="ext">{{ext.toUpperCase()}}</option>
      </select>
      <template v-if="pages>1">
        <button class="flat" :disabled="!page || loading" @click="load('view',page-1)">上一页</button>
        <span>{{page+1}} / {{pages}}</span>
        <button class="flat" :disabled="page+1>=pages || loading" @click="load('view',page+1)">下一页</button>
      </template>
    </div>
    <div v-if="error" class="error row" role="alert"><span class="grow">{{error}}</span><button @click="load()">重试</button></div>
    <div v-else class="box">
      <table aria-label="文件列表">
        <thead><tr>
          <th v-for="[key,label] in columns" :key="key" :class="key" :aria-sort="sort===key ? reverse?'descending':'ascending' : 'none'">
            <button class="flat" @click="order(key)">{{label}}<component v-if="sort===key" :is="reverse?ArrowDown:ArrowUp"/></button>
          </th>
          <th class="actions" aria-label="文件操作"></th>
        </tr></thead>
        <tbody>
          <tr v-for="entry in entries" :key="entry.path" :class="{chosen:selected===entry.path}" tabindex="0"
              @click="selected=entry.path" @dblclick="act('auto',entry)" @keydown.enter.self.prevent="act('auto',entry)"
              @contextmenu.prevent="showMenu(entry,$event)" @keydown.shift.f10.prevent="showMenu(entry,$event)">
            <td><div class="row">
              <component :is="entry.folder ? Folder : formats[extension(entry)]" :class="entry.folder?'folder':extension(entry)"/>
              <div class="grow" :title="entry.path || entry.name">
                <div class="truncate">{{entry.name}}</div>
                <small v-if="query.trim() && entry.path.includes('/')" class="truncate">{{entry.path.slice(0,entry.path.lastIndexOf('/'))}}</small>
              </div>
            </div></td>
            <td>{{date(entry.modified)}}</td>
            <td>{{entry.folder?'—':size(entry.size)}}</td>
            <td><button class="icon" title="更多操作" :aria-label="entry.name+' 的操作'" aria-haspopup="menu" :disabled="acting" @dblclick.stop @click.stop="showMenu(entry,$event)"><Ellipsis/></button></td>
          </tr>
        </tbody>
      </table>
      <p v-if="!entries.length" class="empty-list">{{loading?'正在读取…':query.trim() || filter?'没有匹配的文件':'此处暂无可浏览的文档'}}</p>
    </div>
    <div v-if="menu" class="file-menu" ref="popup" role="menu" aria-label="文件操作" @contextmenu.prevent
         @keydown.down.prevent="moveMenu(1)" @keydown.up.prevent="moveMenu(-1)">
      <button v-for="[verb,icon,label] in menuItems" :key="verb" class="flat" role="menuitem" @click="act(verb,menu.entry)">
        <component :is="icon"/><span class="truncate" :title="label">{{label}}</span>
      </button>
    </div>
  </div>
</template>

<style scoped>
.browser { font-size:13px }
header { margin-bottom:12px }
.crumbs { gap:1px; flex-wrap:wrap; color:var(--muted) }
.crumbs .flat { padding:2px 5px; max-width:210px; color:inherit }
.crumbs [aria-current] { color:var(--accent); font-weight:600 }
.crumbs svg,th svg { width:14px; height:14px }
.toolbar { margin:16px 0 }
.search { position:relative }
.search svg { position:absolute; top:9px; left:11px; color:var(--muted) }
.search input { padding-left:35px }
select { font:inherit; border:1px solid #d7d8e1; border-radius:6px; background:white; padding:7px 12px; min-width:115px }
table { width:100%; table-layout:fixed; border-collapse:collapse; user-select:none }
th { background:#f8f8fa; text-align:left; padding:4px 8px; font-weight:500 }
th button { font-size:12px }
th.modified { width:155px }
th.size { width:105px }
th.actions { width:48px }
td { padding:6px 8px 6px 16px; border-top:1px solid var(--line) }
td:nth-child(2),td:nth-child(3) { color:var(--muted); font-size:12px; font-variant-numeric:tabular-nums }
td:last-child { padding-left:6px }
td small { display:block; color:var(--muted) }
tbody tr:hover { background:#f9f9fb }
tbody tr.chosen { background:#f0efff }
tbody tr:focus-visible { outline-offset:-2px }
.folder { color:#c38621; fill:#fff1d0 }
.txt { color:var(--muted) }
.md { color:var(--accent) }
.docx { color:#2668c9 }
.csv,.xlsx { color:#168159 }
.file-menu { position:fixed; top:0; left:0; z-index:6; border:1px solid var(--line); border-radius:11px; padding:5px; min-width:194px; max-width:300px; max-height:calc(100vh - 16px); overflow:auto; background:white; box-shadow:0 10px 32px #22233c20 }
.file-menu button { width:100%; justify-content:flex-start; padding:7px 10px; gap:10px; color:inherit }
.file-menu button svg { color:var(--muted); width:16px }
.empty-list { text-align:center; color:var(--muted); padding:38px 12px }
.toolbar { flex-wrap:wrap }
.toolbar .search { min-width:150px }
</style>
