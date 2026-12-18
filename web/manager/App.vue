<script setup>
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import {
  Archive, BookOpen, Check, CircleAlert, Copy, DatabaseBackup, ExternalLink, FileText,
  Folder, FolderOpen, HardDrive, History, Library, Logs, Monitor, Network, PanelTop, Pencil, Play, Plus, Settings, ListTree,
  ChevronDown, ChevronRight, Github, RefreshCw, RotateCw, Scale, Settings2, Sparkles, Square, Trash2, Waves, X
} from 'lucide-vue-next'
import LibraryEditor from './LibraryEditor.vue'
import AiSettings from './AiSettings.vue'
import ToolMenu from './ToolMenu.vue'
import FileBrowser from './FileBrowser.vue'
import { request } from './bridge.js'

const settings = [
  ['dataFolder', HardDrive, '数据目录', '打开本地配置与索引所在文件夹'],
  ['logs', Logs, '运行日志', '查看站点运行记录'],
  ['backup', Archive, '备份配置', '仅备份知识库设置，不包含原始文档和密钥'],
  ['restore', DatabaseBackup, '恢复配置', '从备份中恢复知识库设置']
]
const state = ref({ libraries: [], version: '' })
const preferences = computed(() => state.value.preferences)
const selected = ref('')
const current = computed(() => state.value.libraries.find(lib => lib.id === selected.value))
const fileSourceId = ref('')
const fileSource = computed(() => current.value?.sources.find(s => s.id===fileSourceId.value))
const isSettings = ref(false)
const aiEditor = ref(false)
const aiPage = ref(null)
const switches = [
  ['ai', 'AI 问答', '为当前知识库启用星澜和语义检索'],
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

function navigate(target, libraryId) {
  function go() {
    aiEditor.value = false
    if (target === 'new') editor.value = {}
    else if (target === 'upgrade') update('installUpdate')
    else {
      fileSourceId.value = ''
      isSettings.value = target === 'settings'
      if (libraryId) selected.value = libraryId
    }
  }
  if (aiPage.value) aiPage.value.leave(go)
  else go()
}

async function aiSaved() {
  aiEditor.value = false
  await refresh()
  notify('AI 配置已保存')
}

function toggle(field, event) {
  const input = event.target
  const value = field === 'preferredAdapter' ? input.value : input.checked
  // Reflect the last committed value while awaiting the host, including a rejected change.
  if (field === 'preferredAdapter') input.value = current.value.preferredAdapter || ''
  else input.checked = current.value[field] ?? field==='lanAi'
  run('toggle', {id:current.value.id, field, value})
}

function setPreference(field, input) {
  const key = input.type === 'checkbox' ? 'checked' : 'value'
  const value = field === 'closeToTray' ? input.value === 'true' : input[key]
  input[key] = preferences.value[field]
  run('preference', {field, value})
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
  readUpdate()
  poll = setInterval(() => {
    if (!document.hidden && !polling && !busy.value && !editor.value && !confirmation.value.open && !aiEditor.value) refresh()
  }, 3000)
})
onUnmounted(() => { clearInterval(poll); clearTimeout(toastTimer); clearTimeout(updateTimer) })

async function saved(data, savedId) {
  editor.value = null
  fileSourceId.value = ''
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
    if (!['copy', 'open', 'repository', 'license'].includes(action)) await refresh()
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
    <div class="brand"><span class="logo"><Waves /></span>知屿</div>
    <button class="new" :disabled="!initialized || !!busy" @click="navigate('new')"><Plus />新建知识库</button>
    <div class="nav-title row spread">知识库 <span>{{ state.libraries.length }}</span></div>
    <nav aria-label="知识库">
      <button v-for="item in state.libraries" :key="item.id" :title="item.name" :aria-label="item.name"
          :class="{ active: !isSettings && item.id === selected }" @click="navigate('library',item.id)">
        <BookOpen /><span class="grow truncate">{{ item.name }}</span>
        <i v-if="item.running" class="dot" title="运行中"></i>
      </button>
    </nav>
    <div class="aside-footer">
      <button :class="{ active: isSettings }" @click="navigate('settings')" aria-label="应用设置">
        <Settings2 />应用设置<small v-if="state.version">v{{state.version}}</small>
      </button>
      <div v-if="available || updateInfo.state==='downloading'" class="row versions">
        <button v-if="available" class="upgrade" :disabled="!!busy" @click="navigate('upgrade')" title="下载并安装更新，完成后自动重启知屿">
          发现新版本 v{{nextVersion}}
        </button>
        <span v-else-if="updateInfo.state==='downloading'" class="progress" role="status"><RefreshCw class="spin"/>{{updateInfo.message || '正在下载更新…'}}</span>
      </div>
    </div>
  </aside>

  <main :key="aiEditor ? 'ai' : isSettings ? 'settings' : fileSource ? 'files-'+fileSource.id : selected">
    <div class="page" :class="{preferences:isSettings, 'files-page':fileSource}">
      <div v-if="loadingError" role="alert" class="row error connection">
        <CircleAlert /><span class="grow">{{ loadingError }}</span><button @click="refresh()">重试</button>
      </div>
      <AiSettings v-if="aiEditor" ref="aiPage" :libraries="state.libraries" @saved="aiSaved" @cancel="navigate('settings')" />
      <FileBrowser v-else-if="fileSource" :library="current" :source="fileSource" @back="fileSourceId=''" @notify="notify" @started="refresh()" />
      <template v-else-if="isSettings">
        <h1>应用设置</h1>
        <section v-if="preferences" class="startup">
          <h2>启动与关闭</h2>
          <div class="box">
            <label class="setting row">
              <PanelTop/><span class="grow">关闭主窗口时<small id="close-hint">{{ preferences.closeToTray ? '关闭主窗口后，站点将继续在后台运行。' : '退出知屿会停止所有正在运行的站点。' }}</small></span>
              <select aria-label="关闭主窗口时" aria-describedby="close-hint" :value="preferences.closeToTray" :disabled="!!busy" @change="setPreference('closeToTray', $event.target)">
                <option value="false">退出知屿</option>
                <option value="true">最小化到系统托盘</option>
              </select>
            </label>
            <label class="setting row">
              <Monitor/><span class="grow">登录 Windows 时<small id="login-hint">选择是否自动启动知屿，以及是否显示主窗口。</small></span>
              <select aria-label="登录 Windows 时" aria-describedby="login-hint" :value="preferences.login" :disabled="!!busy" @change="setPreference('login', $event.target)">
                <option value="off">不启动</option>
                <option value="window">启动知屿</option>
                <option value="background">在后台启动知屿</option>
              </select>
            </label>
            <label class="setting row">
              <History/><span class="grow">启动知屿时恢复上次运行的站点<small id="restore-hint">手动停止后不再恢复。恢复失败的站点会在下次启动时重试。</small></span>
              <input type="checkbox" role="switch" aria-label="启动知屿时恢复上次运行的站点" aria-describedby="restore-hint" :checked="preferences.restoreSites" :disabled="!!busy" @change="setPreference('restoreSites', $event.target)" />
            </label>
          </div>
        </section>
        <section>
          <h2>智能服务</h2>
          <button class="setting row" aria-label="AI 配置" :disabled="!!busy || !initialized" @click="aiEditor=true">
            <Sparkles/><span class="grow">AI 配置<small>星澜 · Astra 的问答模型、本地搜索与知识库授权</small></span><ChevronRight/>
          </button>
        </section>
        <section>
          <h2>数据管理</h2>
          <div class="box">
            <button v-for="[action, Icon, title, text] in settings" :key="action" class="setting row" :aria-label="title" :disabled="!!busy" @click="run(action)">
              <component :is="Icon" />
              <span class="grow">{{title}}<small>{{text}}</small></span>
              <RefreshCw v-if="busy===action" class="spin"/><ChevronRight v-else-if="['backup','restore'].includes(action)"/><ExternalLink v-else/>
            </button>
          </div>
        </section>
        <section>
          <h2>关于知屿</h2>
          <div class="box about">
            <div class="row">
              <span class="logo"><Waves/></span>
              <div class="grow"><h3>知屿 <small>v{{state.version}}</small></h3>
                <small>作者　BGD · Aye 与 gpt 6.3 astra</small>
              </div>
              <button :disabled="updating || !!busy" @click="update('update')">
                <RefreshCw v-if="updating" class="spin"/>{{updateInfo.state==='downloading'?'正在更新…':updating?'检查中…':'检查更新'}}
              </button>
            </div>
            <p v-if="updateInfo.message" role="status" class="hint runtime" :class="{error:updateInfo.state==='error'}">{{updateInfo.message}}</p>
            <div class="row about-links">
              <small class="grow">AI 助理　星澜 · Astra</small>
              <button class="flat" @click="run('repository')"><Github/>GitHub</button>
              <button class="flat" @click="run('license')"><Scale/>AGPL-3.0</button>
            </div>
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
          <div v-for="[field,label,hint] in switches" :key="field" class="row switch-item">
            <ToolMenu v-if="field==='lan'" label="局域网设置" :icon="Settings" class="lan-settings">
              <label class="lan-ai">允许局域网使用星澜<input type="checkbox" role="switch" :checked="current.lanAi ?? true" :disabled="!!busy" @change="toggle('lanAi',$event)" /></label>
            </ToolMenu>
            <label :title="hint">
              {{label}}<input type="checkbox" role="switch" :aria-label="label" :checked="current[field]" :disabled="!!busy" @change="toggle(field,$event)" />
            </label>
          </div>
        </section>
        <div v-if="current.ai && current.aiSummary" class="row ai-overview" :title="current.aiStatus">
          <Sparkles/>
          <span class="grow truncate" role="status">{{current.aiSummary}}</span>
        </div>

        <section>
          <div class="row spread address-heading">
            <h2>访问地址</h2>
            <ToolMenu v-if="current.lan" label="访问设置" :icon="Settings2">
              <label>首选网卡
                <select aria-label="首选网卡" :value="current.preferredAdapter || ''" :disabled="!!busy" @change="toggle('preferredAdapter',$event)">
                  <option value="">自动选择</option>
                  <option v-if="current.preferredAdapter && !adapters.some(n=>n.id===current.preferredAdapter)" :value="current.preferredAdapter" disabled>原网卡不可用</option>
                  <option v-for="adapter in adapters" :key="adapter.id + adapter.address" :value="adapter.id">{{adapter.name}} · {{adapter.address}}</option>
                </select>
              </label>
              <small>只影响地址排序，其他可用网卡仍提供只读访问。</small>
            </ToolMenu>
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
          <p v-if="current.lan && current.networkStatus" class="hint runtime">{{current.networkStatus}}</p>
        </section>
        <section>
          <h2>文档源 <span class="count">{{ current.sources.length }}</span></h2>
          <div class="box">
            <div v-for="source in current.sources" :key="source.id" class="source row" :class="{ muted: !source.enabled }">
              <component :is="/\.(md|csv|txt|xlsx|docx)$/i.test(source.path) ? FileText : Folder" />
              <div class="grow"><div class="truncate" :title="source.name">{{ source.name }}</div>
                <div class="hint truncate" :title="source.path">{{ source.path }}</div></div>
              <small v-if="!source.enabled">已禁用</small>
              <div class="row icons">
                <button class="icon" :title="source.enabled ? '文件列表' : '请先启用文档源'" aria-label="文件列表" :disabled="!!busy || !source.enabled" @click="fileSourceId=source.id"><ListTree/></button>
                <button class="icon" :title="source.enabled ? '打开文件夹' : '请先启用文档源'" aria-label="打开文件夹" :disabled="!!busy || !source.enabled" @click="run('fileAction',{id:current.id,sourceId:source.id,path:'',verb:'folder'})"><FolderOpen/></button>
              </div>
            </div>
            <div v-if="!current.sources.length" class="hint inset row spread">尚未绑定文档源。
              <button :disabled="!!busy" @click="editor = { library: current }"><FolderOpen />添加文档源</button>
            </div>
          </div>
          <p v-if="current.home" class="hint runtime truncate" :title="current.home">首页　{{ current.home }}</p>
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
.aside-footer small { font-variant-numeric:tabular-nums }
.aside-footer button.upgrade { margin:0; color:var(--accent); background:#ebeafd; font-weight:600; font-size:13px; padding:6px 10px; justify-content:center }
.aside-footer button.upgrade:hover { background:#e3e1fc }
.progress { display:flex; align-items:center; color:var(--accent); font-size:12px; gap:5px; overflow-wrap:anywhere }
.ai-overview { margin-top:7px; min-height:26px; font-size:13px; color:var(--muted); overflow-wrap:anywhere }
.ai-overview > svg { color:var(--accent) }
.ai-overview + section { margin-top:14px }
.address-heading { margin-bottom:9px }
.address-heading label { font-size:13px; display:block; margin:5px }
.address-heading small { display:block; margin:5px }
.address-heading select, .startup select { font:inherit; font-weight:400; color:#41424b; border:1px solid #dcdde3; border-radius:6px; padding:6px; background:white }
.address-heading select { display:block; width:260px; margin:8px 0 }
.startup .setting { line-height:20px }
.startup select { width:152px; font-size:13px }
.preferences { padding-block:26px 20px }
.files-page { width:min(1040px,92%); padding-block:26px }
.preferences section { margin-top:19px }
.preferences h2 { margin-bottom:8px }
.setting { width:100%; justify-content:flex-start; padding:11px 15px; text-align:left; font-size:14px; font-weight:500; box-shadow:none; border-color:var(--line); border-radius:10px }
.box .setting { border-radius:0; border:0 }
.box .setting + .setting { border-top:1px solid var(--line) }
.setting small { display:block; margin-top:1px; white-space:normal }
.setting > svg:last-child { width:15px; height:15px; color:var(--muted) }
.about { padding:13px 15px 8px }
.about .logo { width:36px; height:36px }
.about-links { margin-top:10px; padding-top:6px; border-top:1px solid var(--line) }
.about-links button { color:var(--accent); gap:5px }
button.more-addresses { width:100%; padding:7px; border-radius:0; border-top:1px solid var(--line); font-size:12px; color:var(--muted) }
.more-addresses .opened { transform:rotate(180deg) }
</style>
