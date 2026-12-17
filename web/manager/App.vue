<script setup>
import { computed, onMounted, onUnmounted, ref } from 'vue'
import {
  Archive, BookOpen, Check, CircleAlert, Copy, DatabaseBackup, ExternalLink, FileText,
  Folder, FolderOpen, HardDrive, Library, Logs, Monitor, Network, Pencil, Play, Plus,
  RefreshCw, RotateCw, Settings2, Sparkles, Square, Trash2, Waves, X
} from 'lucide-vue-next'
import LibraryEditor from './LibraryEditor.vue'
import { request } from './bridge.js'

const settings = [
  ['aiConfig', Sparkles, 'AI 配置', '设置模型和服务接口。未配置时仍可阅读和搜索文档。'],
  ['dataFolder', HardDrive, '数据目录', '查看知屿在本机保存的配置与数据。'],
  ['logs', Logs, '运行日志', '查看站点启动、文档更新等运行记录。'],
  ['backup', Archive, '备份配置', '保存知识库列表与路径配置。备份不包含原始文档和 AI 密钥。'],
  ['restore', DatabaseBackup, '恢复配置', '从备份文件中恢复知识库列表与路径配置。'],
  ['update', ExternalLink, '查看更新', '在浏览器中打开 GitHub 最新版本页面。访问私有仓库需登录。']
]
const state = ref({ libraries: [], version: '' })
const selected = ref('')
const current = computed(() => state.value.libraries.find(lib => lib.id === selected.value))
const isSettings = ref(false)
const initialized = ref(false)
const loadingError = ref('')
const busy = ref('')
const editor = ref(null)
const confirmation = ref()
const deleteTarget = ref(null)
const toast = ref(null)
let poll, toastTimer, generation = 0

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

onMounted(() => {
  refresh()
  poll = setInterval(() => {
    if (!document.hidden && !polling && !busy.value && !editor.value && !confirmation.value.open) refresh()
  }, 3000)
})
onUnmounted(() => { clearInterval(poll); clearTimeout(toastTimer) })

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
    const result = await request(action, data)
    if (action === 'update' && result) notify(result)
    if (action === 'copy') notify('已复制链接')
    if (action === 'rebuild') notify('已提交重建请求')
    if (action === 'delete') notify('已删除知识库，原始文件已保留')
  } catch (e) {
    notify(e.message, true)
  } finally {
    if (!['copy', 'open', 'update'].includes(action)) await refresh()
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
      <button :class="{ active: isSettings }" @click="isSettings = true">
        <Settings2 />应用设置<small>{{ state.version }}</small>
      </button>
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
          <div v-for="[action, Icon, title, text] in settings" :key="action" class="setting row">
            <component :is="Icon" />
            <div class="grow"><h3>{{ title }}</h3><p class="hint">{{ text }}</p></div>
            <button :disabled="!!busy" @click="run(action)">
              {{ busy === action ? '处理中…' : title }}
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
        <p class="summary"><template v-if="current.running">{{ current.count ?? 0 }} 篇文档　·　</template>{{ current.sources.length }} 个文档源　·　端口 {{ current.port || '自动' }}</p>
        <div class="row controls">
          <button v-if="current.running" class="primary" :disabled="!!busy" @click="service('open')"><ExternalLink />打开站点</button>
          <button v-else class="primary" :disabled="!!busy" @click="service('start')"><Play />启动站点</button>
          <button v-if="current.running" :disabled="!!busy" @click="service('stop')"><Square />停止</button>
          <button v-if="current.running" :disabled="!!busy" @click="service('restart')"><RotateCw />重启</button>
          <button v-if="current.running" :disabled="!!busy" @click="service('rebuild')"><RefreshCw :class="{ spin: busy === 'rebuild' }" />重建索引</button>
        </div>
        <p v-if="current.running && current.status" class="hint runtime">{{ current.status }}</p>

        <section>
          <h2>访问地址</h2>
          <div class="box">
            <div v-for="(url, index) in current.urls" :key="url" class="row address">
              <component :is="index === 0 ? Monitor : Network" />
              <span class="address-type">{{ index === 0 ? '本机' : '局域网' }}</span>
              <code class="grow truncate" :title="url">{{ url }}</code>
              <div class="row icons">
                <button class="icon" title="复制链接" :disabled="!!busy" @click="run('copy', { text: url })"><Copy /></button>
                <button class="icon" title="在浏览器打开" :disabled="!!busy || !current.running" @click="run('open', { id: current.id, url })"><ExternalLink /></button>
              </div>
            </div>
            <p v-if="!current.urls?.length" class="hint inset">启动站点后可查看访问地址。</p>
          </div>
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
        </section>
        <section>
          <h2>站点设置</h2>
          <div class="row properties">
            <span>自动刷新　{{ current.autoRefresh ? '开' : '关' }}</span>
            <span>局域网访问　{{ current.lan ? '开' : '关' }}</span>
            <span>AI 问答　{{ current.ai ? '开' : '关' }}</span>
          </div>
          <p class="hint truncate" :title="current.home">首页　{{ current.home || '自动生成' }}</p>
          <p v-if="current.ai && current.aiStatus" class="hint runtime">{{ current.aiStatus }}</p>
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
