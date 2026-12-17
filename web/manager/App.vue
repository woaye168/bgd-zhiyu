<script setup>
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import {
  Archive, BookOpen, Check, CircleAlert, Copy, DatabaseBackup, ExternalLink, FileText,
  Folder, FolderOpen, HardDrive, Library, Logs, Monitor, Network, Pencil, Play, Plus,
  ChevronDown, Download, RefreshCw, RotateCw, Settings2, Sparkles, Square, Trash2, Waves, X
} from 'lucide-vue-next'
import LibraryEditor from './LibraryEditor.vue'
import AiSettings from './AiSettings.vue'
import { request } from './bridge.js'

const settings = [
  ['dataFolder', HardDrive, '数据目录', '查看知屿在本机保存的配置与数据。'],
  ['logs', Logs, '运行日志', '查看站点启动、文档更新等运行记录。'],
  ['backup', Archive, '备份配置', '保存知识库列表与路径配置。备份不包含原始文档和 AI 密钥。'],
  ['restore', DatabaseBackup, '恢复配置', '从备份文件中恢复知识库列表与路径配置。']
]
const state = ref({ libraries: [], version: '' })
const selected = ref('')
const current = computed(() => state.value.libraries.find(lib => lib.id === selected.value))
const isSettings = ref(false)
const aiEditor = ref(false)
const aiConfigured = ref(false)
const switches = [
  ['ai', 'AI 问答', '在本机地址提供问答和语义检索'],
  ['lan', '局域网访问', '允许同一网络内的设备读取本站文档，仅在可信网络开启'],
  ['autoRefresh', '自动刷新', '定期检查文档变化，自动更新索引']
]
const showOther = ref(false)
const adapters = computed(() => current.value?.adapters || [])
const otherCount = computed(() => Math.max(0,(current.value?.urls?.length || 0) - 2))
const visibleUrls = computed(() => {
  const lib = current.value
  if (!lib?.urls) return []
  return lib.urls.slice(0,lib.lan ? (showOther.value ? lib.urls.length : 2) : 1)
})
watch([selected, () => current.value?.lan, () => current.value?.running], () => {showOther.value = false})
const updateInfo = ref({state:'idle', version:'', message:''})
const available = computed(() => updateInfo.value.state === 'available')
const updating = computed(() => ['checking','downloading'].includes(updateInfo.value.state))
const nextVersion = computed(() => updateInfo.value.version?.replace(/^v/i,'') || '')
const initialized = ref(false)
const loadingError = ref('')
const busy = ref('')
const editor = ref(null)
const confirmation = ref()
const deleteTarget = ref(null)
const toast = ref(null)
let poll, toastTimer, updateTimer, generation = 0

function notify(message, error = false) {
  clearTimeout(toastTimer)
  toast.value = { message, error }
  toastTimer = setTimeout(() => toast.value = null, error ? 7500 : 2800)
}

let polling = false
async function refresh(savedId = '') {
  const token = ++generation
  polling = true
  try {
    const result = await request('list')
    if (token !== generation) return
    state.value = result
    if (savedId) selected.value = savedId
    if (!current.value) selected.value = result.libraries[0]?.id || ''
    initialized.value = true
    loadingError.value = ''
  } catch (e) {
    if (token === generation) loadingError.value = e.message
  } finally {
    if (token === generation) polling = false
  }
}

async function checkAi() {
  try {
    const result = await request('aiGet')
    aiConfigured.value = !!(result.baseUrl && result.models.length && !result.warning)
  } catch { aiConfigured.value = false }
}

async function aiSaved() {
  aiEditor.value = false
  await Promise.all([refresh(),checkAi()])
  notify('AI 配置已保存')
}

function toggle(field, event) {
  const input = event.target
  const value = field === 'preferredAdapter' ? input.value : input.checked
  // Reflect the last committed value while awaiting the host, including a rejected change.
  if (field === 'preferredAdapter') input.value = current.value.preferredAdapter || ''
  else input.checked = !!current.value[field]
  run('toggle', {id:current.value.id, field, value})
}

async function readUpdate() {
  clearTimeout(updateTimer)
  try {
    const previous = updateInfo.value.state
    updateInfo.value = await request('updateStatus')
    if (updating.value) updateTimer = setTimeout(readUpdate, 800)
    else if (previous === 'downloading' && updateInfo.value.state === 'error') notify(updateInfo.value.message, true)
  } catch (e) { updateInfo.value = {state:'error',message:e.message} }
}

async function update(action) {
  if (busy.value || updating.value) return
  busy.value = action
  updateInfo.value = action === 'installUpdate'
    ? {state:'downloading',message:'正在准备下载…'}
    : {state:'checking',message:'正在检查更新…'}
  try {
    await request(action)
    await readUpdate()
  } catch (e) {
    updateInfo.value = {state:'error',message:e.message}
    notify(e.message,true)
  } finally { busy.value = '' }
}

onMounted(() => {
  refresh()
  checkAi()
  readUpdate()
  poll = setInterval(() => {
    if (!document.hidden && !polling && !busy.value && !editor.value && !confirmation.value.open && !aiEditor.value) refresh()
  }, 3000)
})
onUnmounted(() => { clearInterval(poll); clearTimeout(toastTimer); clearTimeout(updateTimer) })

async function saved(data, savedId) {
  editor.value = null
  isSettings.value = false
  await refresh(savedId)
  notify(data.id ? '已保存更改' : '已创建知识库')
}

function confirmDelete() {
  deleteTarget.value = current.value
  confirmation.value.showModal()
}

async function run(action, data = {}) {
  if (busy.value) return
  busy.value = action
  try {
    await request(action, data)
    if (action === 'copy') notify('已复制链接')
    if (action === 'rebuild') notify('已提交重建请求')
    if (action === 'delete') notify('已删除知识库，原始文件已保留')
  } catch (e) {
    notify(e.message, true)
  } finally {
    if (!['copy', 'open'].includes(action)) await refresh()
    busy.value = ''
  }
}

function service(action) {
  if (current.value) run(action, { id: current.value.id })
}

function confirmed() {
  confirmation.value.close()
  run('delete', { id: deleteTarget.value.id })
}
</script>

<template>
  <aside>
    <div class="brand"><span class="logo"><Waves /></span>BGD · 知屿</div>
    <button class="new" :disabled="!initialized || !!busy" @click="editor = {}"><Plus />新建知识库</button>
    <div class="nav-title row spread">知识库 <span>{{ state.libraries.length }}</span></div>
    <nav aria-label="知识库">
      <button v-for="item in state.libraries" :key="item.id" :title="item.name"
          :class="{ active: !isSettings && item.id === selected }" @click="selected = item.id; isSettings = false">
        <BookOpen /><span class="grow truncate">{{ item.name }}</span>
        <i v-if="item.running" class="dot" title="运行中"></i>
      </button>
    </nav>
    <div class="aside-footer">
      <button :disabled="!!busy || !initialized" @click="aiEditor=true"><Sparkles/>AI 配置</button>
      <button :class="{ active: isSettings }" @click="isSettings = true"><Settings2 />应用设置</button>
      <div class="row versions">
        <small v-if="state.version">v{{state.version}}</small>
        <button v-if="available" class="upgrade" :disabled="!!busy" @click="update('installUpdate')" title="下载并安装更新，完成后自动重启知屿">
          发现新版本 v{{nextVersion}}
        </button>
        <span v-else-if="updateInfo.state==='downloading'" class="progress" role="status"><RefreshCw class="spin"/>{{updateInfo.message || '正在下载更新…'}}</span>
      </div>
    </div>
  </aside>

  <main :key="isSettings ? 'settings' : selected">
    <div class="page">
      <div v-if="loadingError" role="alert" class="row error connection">
        <CircleAlert /><span class="grow">{{ loadingError }}</span><button @click="refresh()">重试</button>
      </div>
      <template v-if="isSettings">
        <h1>应用设置</h1>
        <section>
          <div class="setting row">
            <Sparkles/><div class="grow"><h3>AI 配置</h3><p class="hint">选择问答模型、下载本地模型，指定启用 AI 的知识库。</p></div>
            <button :disabled="!!busy" @click="aiEditor=true">配置 AI</button>
          </div>
          <div v-for="[action, Icon, title, text] in settings" :key="action" class="setting row">
            <component :is="Icon" />
            <div class="grow"><h3>{{ title }}</h3><p class="hint">{{ text }}</p></div>
            <button :disabled="!!busy" @click="run(action)">
              {{ busy === action ? '处理中…' : title }}
            </button>
          </div>
          <div class="setting row">
            <Download/>
            <div class="grow">
              <h3>版本更新 · {{state.version}}</h3>
              <p role="status" class="hint runtime" :class="{error:updateInfo.state==='error'}">{{updateInfo.message || '启动时自动检查一次更新。'}}</p>
            </div>
            <button :disabled="updating || !!busy" @click="update('update')">
              <RefreshCw v-if="updating" class="spin"/>{{updateInfo.state==='downloading'?'正在更新…':updating?'检查中…':'检查更新'}}
            </button>
          </div>
        </section>
      </template>
      <template v-else-if="current">
        <header class="row">
          <h1 class="truncate" :title="current.name">{{ current.name }}</h1>
          <span class="status" :class="{ live: current.running }"><i class="dot"></i>{{ current.running ? '运行中' : '已停止' }}</span>
          <div class="row end">
            <button class="flat" :disabled="!!busy" @click="editor = { library: current }"><Pencil />编辑</button>
            <button class="icon danger" :disabled="!!busy" title="删除知识库" @click="confirmDelete"><Trash2 /></button>
          </div>
        </header>
        <p class="summary">{{current.running ? current.status || `${current.count ?? 0} 篇文档` : `${current.sources.length} 个文档源`}}　·　端口 {{ current.port || '自动' }}</p>
        <div class="row controls">
          <button v-if="current.running" class="primary" :disabled="!!busy" @click="service('open')"><ExternalLink />打开站点</button>
          <button v-else class="primary" :disabled="!!busy" @click="service('start')"><Play />启动站点</button>
          <button v-if="current.running" :disabled="!!busy" @click="service('stop')"><Square />停止</button>
          <button v-if="current.running" :disabled="!!busy" @click="service('restart')"><RotateCw />重启</button>
          <button v-if="current.running" :disabled="!!busy" @click="service('rebuild')"><RefreshCw :class="{ spin: busy === 'rebuild' }" />重建索引</button>
        </div>
        <section class="box toggle-group" aria-label="站点开关">
          <label v-for="[field,label,hint] in switches" :key="field" :title="hint">
            {{label}}<input type="checkbox" role="switch" :checked="current[field]" :disabled="!!busy" @change="toggle(field,$event)" />
          </label>
        </section>
        <div v-if="current.ai" class="row ai-overview">
          <Sparkles/>
          <span class="grow" role="status">{{ current.running && current.aiStatus ? current.aiStatus : !aiConfigured ? '请先配置支持工具调用的问答模型。' : current.running ? '在本机站点中提问' : '启动站点后可在本机提问' }}</span>
          <button v-if="!aiConfigured" class="flat" :disabled="!!busy" @click="aiEditor=true">配置 AI</button>
          <button v-else-if="current.running" class="flat" :disabled="!!busy" @click="run('open',{id:current.id,url:current.urls[0]})">打开本机链接<ExternalLink/></button>
        </div>

        <section>
          <div class="row spread address-heading">
            <h2>访问地址</h2>
            <label v-if="current.lan" class="row">首选网卡
              <select aria-label="首选网卡" :value="current.preferredAdapter || ''" :disabled="!!busy" @change="toggle('preferredAdapter',$event)">
                <option value="">自动选择</option>
                <option v-if="current.preferredAdapter && !adapters.some(n=>n.id===current.preferredAdapter)" :value="current.preferredAdapter" disabled>原网卡不可用</option>
                <option v-for="adapter in adapters" :key="adapter.id + adapter.address" :value="adapter.id">{{adapter.name}} · {{adapter.address}}</option>
              </select>
            </label>
          </div>
          <div class="box">
            <div v-for="(url, index) in visibleUrls" :key="url" class="row address">
              <component :is="index === 0 ? Monitor : Network" />
              <span class="address-type">{{ index === 0 ? '本机' : index === 1 ? '局域网' : '其他' }}</span>
              <code class="grow truncate" :title="url">{{ url }}</code>
              <div class="row icons">
                <button class="icon" title="复制链接" :disabled="!!busy" @click="run('copy', { text: url })"><Copy /></button>
                <button class="icon" title="在浏览器打开" :disabled="!!busy || !current.running" @click="run('open', { id: current.id, url })"><ExternalLink /></button>
              </div>
            </div>
            <button v-if="current.lan && otherCount" class="flat more-addresses" :aria-expanded="showOther" @click="showOther=!showOther">
              <ChevronDown :class="{opened:showOther}"/>{{showOther ? '收起其他地址' : `其他局域网地址（${otherCount}）`}}
            </button>
            <p v-if="!current.urls?.length" class="hint inset">启动站点后可查看访问地址。</p>
          </div>
          <p v-if="current.lan" class="hint runtime">{{current.networkStatus || (adapters.length > 1 ? '首选网卡仅影响地址排序，其他可用网卡也会提供只读访问。' : '同一局域网内的设备可只读访问本站，请仅在可信网络开启。')}}</p>
        </section>
        <section>
          <h2>文档源 <span class="count">{{ current.sources.length }}</span></h2>
          <div class="box">
            <div v-for="source in current.sources" :key="source.id" class="source row" :class="{ muted: !source.enabled }">
              <component :is="/\.(md|csv)$/i.test(source.path) ? FileText : Folder" />
              <div class="grow"><div class="truncate" :title="source.name">{{ source.name }}</div>
                <div class="hint truncate" :title="source.path">{{ source.path }}</div></div>
              <small v-if="!source.enabled">已禁用</small>
            </div>
            <div v-if="!current.sources.length" class="hint inset row spread">尚未绑定文档源。
              <button :disabled="!!busy" @click="editor = { library: current }"><FolderOpen />添加文档源</button>
            </div>
          </div>
          <p class="hint runtime truncate" :title="current.home">首页　{{ current.home || '自动生成' }}</p>
        </section>
      </template>
      <template v-else-if="initialized">
        <h1>我的知识库</h1>
        <p class="summary">将本地文档发布为独立站点，在浏览器中阅读和搜索。</p>
        <section class="empty">
          <Library /><h2>创建第一个知识库</h2>
          <p>选择文件夹或单个 Markdown、CSV 文件，原始文档保留在原处。</p>
          <button class="primary" :disabled="!!busy" @click="editor = {}"><Plus />新建知识库</button>
        </section>
      </template>
      <p v-else-if="!loadingError" class="hint">正在读取知识库…</p>
    </div>
  </main>

  <LibraryEditor v-if="editor" :library="editor.library" @cancel="editor = null" @saved="saved" />
  <AiSettings v-if="aiEditor" :libraries="state.libraries" @saved="aiSaved" @cancel="aiEditor=false" />
  <dialog ref="confirmation" class="confirmation" aria-labelledby="confirm-title">
    <h2 id="confirm-title">删除知识库？</h2>
    <p>将移除「{{ deleteTarget?.name }}」及其站点设置。原始文件和其他知识库不受影响。</p>
    <div class="row end">
      <button autofocus @click="confirmation.close()">取消</button>
      <button class="destructive" @click="confirmed">确认删除</button>
    </div>
  </dialog>
  <div v-if="toast" class="row toast" role="status">
    <CircleAlert v-if="toast.error" /><Check v-else />{{ toast.message }}
    <button class="icon" aria-label="关闭提示" @click="toast = null"><X /></button>
  </div>
</template>

<style scoped>
.versions { margin:6px 0 2px 9px; min-height:24px; gap:6px; flex-wrap:wrap }
.versions small { margin:0; font-variant-numeric:tabular-nums }
.aside-footer button.upgrade { margin:0; width:auto; color:var(--accent); background:#ebeafd; font-weight:600; font-size:12px; padding:2px 6px }
.aside-footer button.upgrade:hover { background:#e3e1fc }
.progress { display:flex; align-items:center; color:var(--accent); font-size:12px; gap:5px; overflow-wrap:anywhere }
.ai-overview { margin-top:7px; min-height:26px; font-size:13px; color:var(--muted); overflow-wrap:anywhere }
.ai-overview > svg,.ai-overview .flat { color:var(--accent) }
.ai-overview .flat { padding:2px 5px }
.ai-overview + section { margin-top:14px }
.address-heading { margin-bottom:9px }
.address-heading label { font-size:12px; color:var(--muted); font-weight:400 }
.address-heading select { font:inherit; color:#41424b; border:1px solid #dcdde3; border-radius:6px; padding:4px 6px; background:white; max-width:min(300px,38vw) }
button.more-addresses { width:100%; padding:7px; border-radius:0; border-top:1px solid var(--line); font-size:12px; color:var(--muted) }
.more-addresses .opened { transform:rotate(180deg) }
</style>
