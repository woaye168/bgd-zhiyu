<script setup>
import { nextTick, onMounted, ref } from 'vue'
import {
  ArrowDown, ArrowUp, FilePlus2, FolderOpen, FolderPlus, Trash2, X
} from 'lucide-vue-next'
import { request } from './bridge.js'

const props = defineProps({ library: Object })
const emit = defineEmits(['saved', 'cancel'])
const dialog = ref()
const sourceList = ref()
const busy = ref(false)
const error = ref('')
const original = props.library
// Each dialog owns a draft. No references to polling results or runtime fields are saved.
const name = ref(original?.name ?? '')
const port = ref(original?.port || '')
const home = ref(original?.home ?? '')
const ignore = ref((original?.ignore || []).join('\n'))
const lan = ref(original?.lan ?? false)
const autoRefresh = ref(original?.autoRefresh ?? true)
const ai = ref(original?.ai ?? false)
let serial = 0
const sources = ref((original?.sources || []).map(source => ({ ...source, key: ++serial })))
onMounted(() => dialog.value.showModal())

function move(index, delta) {
  const list = sources.value
  list.splice(index + delta, 0, list.splice(index, 1)[0])
}

async function pick(kind) {
  if (busy.value) return
  error.value = ''
  busy.value = true
  try {
    const path = await request('pick', { kind })
    if (!path) return
    if (kind === 'home') {
      home.value = path
      return
    }
    if (sources.value.some(item => item.path.toLowerCase() === path.toLowerCase())) {
      error.value = '这个文档源已添加到当前知识库。'
      return
    }
    const leaf = path.split(/[\\/]/).filter(Boolean).pop() || path
    sources.value.push({ id: '', key: ++serial, path, name: leaf, enabled: true })
    await nextTick()
    sourceList.value.lastElementChild.scrollIntoView({ block: 'nearest' })
  } catch (e) {
    error.value = e.message
  } finally {
    busy.value = false
  }
}

async function save() {
  if (busy.value) return
  if (!name.value.trim()) return error.value = '请填写知识库名称。'
  if (sources.value.some(item => !item.name.trim())) return error.value = '文档源名称不能为空。'
  error.value = ''
  busy.value = true
  const data = {
    id: original?.id || '', name: name.value.trim(), port: Number(port.value || 0),
    home: home.value, lan: lan.value, autoRefresh: autoRefresh.value, ai: ai.value,
    ignore: ignore.value.split('\n').map(line => line.trim()).filter(Boolean),
    sources: sources.value.map(({ id, name, path, enabled }) => ({ id, name: name.trim(), path, enabled }))
  }
  try {
    const savedId = await request('save', data)
    emit('saved', data, savedId)
  } catch (e) {
    error.value = e.message
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <dialog ref="dialog" class="editor" aria-labelledby="editor-title" @cancel.prevent="!busy && emit('cancel')">
    <form @submit.prevent="save">
      <header class="row spread">
        <h2 id="editor-title">{{ original ? '编辑知识库' : '新建知识库' }}</h2>
        <button type="button" class="icon" aria-label="关闭" :disabled="busy" @click="emit('cancel')"><X /></button>
      </header>
      <div class="fields">
        <fieldset :disabled="busy">
          <div class="row form-top">
            <label class="grow">知识库名称<input v-model="name" autofocus required placeholder="例如：游戏设计文档" /></label>
            <label class="port">端口<input v-model="port" type="number" min="1024" max="65535" placeholder="自动分配" /></label>
          </div>
          <div class="row spread">
            <h3>文档源 <span class="count">{{ sources.length }}</span></h3>
            <div class="row">
              <button type="button" @click="pick('folder')"><FolderPlus />添加文件夹</button>
              <button type="button" @click="pick('file')"><FilePlus2 />添加文件</button>
            </div>
          </div>
          <p class="hint">支持文件夹、单个 Markdown 或 CSV 文件。移除文档源会保留原始文件。</p>
          <div v-if="sources.length" ref="sourceList" class="box source-list">
            <div v-for="(item, i) in sources" :key="item.key" class="source-editor row">
              <input v-model="item.enabled" type="checkbox" role="switch" :aria-label="`启用 ${item.name}`" title="启用文档源" />
              <div class="grow">
                <input v-model="item.name" required :aria-label="`文档源 ${i + 1} 名称`" />
                <div class="hint truncate" :title="item.path">{{ item.path }}</div>
              </div>
              <div class="row icons">
                <button type="button" class="icon" :disabled="!i" title="上移" @click="move(i, -1)"><ArrowUp /></button>
                <button type="button" class="icon" :disabled="i === sources.length - 1" title="下移" @click="move(i, 1)"><ArrowDown /></button>
                <button type="button" class="icon danger" title="移除文档源" @click="sources.splice(i, 1)"><Trash2 /></button>
              </div>
            </div>
          </div>
          <label for="home">首页文档</label>
          <div class="row">
            <input id="home" class="grow" :value="home" :title="home" readonly placeholder="默认展示知识库名称和文档源列表" />
            <button v-if="home" type="button" class="icon" title="恢复默认首页" @click="home = ''"><X /></button>
            <button type="button" @click="pick('home')"><FolderOpen />选择 Markdown</button>
          </div>
          <label>忽略规则<textarea v-model="ignore" rows="2" placeholder="每行一条规则" spellcheck="false"></textarea></label>
          <div class="toggle-group">
            <label><input v-model="autoRefresh" type="checkbox" role="switch" />自动刷新</label>
            <label><input v-model="lan" type="checkbox" role="switch" />局域网访问</label>
            <label><input v-model="ai" type="checkbox" role="switch" />AI 问答</label>
          </div>
          <p v-if="lan" class="hint">开启后，同一局域网内的其他设备可以访问本站。</p>
        </fieldset>
      </div>
      <footer class="row">
        <span class="grow error" role="alert">{{ error }}</span>
        <button type="button" :disabled="busy" @click="emit('cancel')">取消</button>
        <button type="submit" class="primary" :disabled="busy">{{ original ? '保存更改' : '创建知识库' }}</button>
      </footer>
    </form>
  </dialog>
</template>
