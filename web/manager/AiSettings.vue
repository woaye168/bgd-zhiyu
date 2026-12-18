<script setup>
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { ArrowLeft, Download, Ellipsis, FolderOpen, RefreshCw, Trash2, X } from 'lucide-vue-next'
import ModelPicker from './ModelPicker.vue'
import ToolMenu from './ToolMenu.vue'
import { request } from './bridge.js'

const props = defineProps({ libraries: Array })
const emit = defineEmits(['cancel', 'saved'])
const original = ref(null), form = ref(null), baseline = ref(null), discard = ref(null)
const busy = ref(''), error = ref(''), feedback = ref(''), failed = ref(false)
const localModels = [
  {kind:'embedding', label:'向量模型', name:'BGE-M3'},
  {kind:'reranker', label:'重排模型', name:'BGE-Reranker-v2-M3'}
]
const download = ref({busy:false})
const downloading = computed(() => download.value.busy)
const percent = computed(() => Math.min(100, Math.max(0, download.value.percent || 0)))
const allSelected = computed(() => form.value?.enabledIds.length === props.libraries.length)
let timer, closed = false, progressToken = 0, onDiscard

function snapshot(config) {
  return config && JSON.stringify({...config, enabledIds:[...config.enabledIds].sort()})
}
const dirty = computed(() => snapshot(form.value) !== snapshot(baseline.value))
function reportDirty(value) {
  window.zhiyuDirty = value
  request('dirty',{value}).catch(()=>{})
}
watch(dirty, reportDirty, {immediate:true})
watch(() => [form.value?.baseUrl, form.value?.apiKey, form.value?.defaultModel, form.value?.clearKey], () => {
  feedback.value = ''
}, {flush:'sync'})

function leave(go) {
  if (busy.value) return
  if (!dirty.value) return go()
  onDiscard = go
  discard.value.showModal()
}
defineExpose({ leave })

function bytes(value) {
  const size = Math.max(0, Number(value) || 0)
  const unit = size >= 1e9 ? 3 : size >= 1e6 ? 2 : size >= 1e3 ? 1 : 0
  return `${Number((size / 1000 ** unit).toFixed(2))} ${['B','KB','MB','GB'][unit]}`
}

onMounted(load)
onUnmounted(() => { closed = true; clearTimeout(timer); reportDirty(false) })

async function perform(action, task) {
  if (busy.value) return
  error.value = ''
  busy.value = action
  try { await task() } catch (e) { error.value = e.message }
  finally { busy.value = '' }
}

function load() {
  perform('load', async () => {
    const config = await request('aiGet')
    original.value = config
    const models = [...new Set([config.defaultModel, ...config.models].filter(Boolean))]
    const data = {
      baseUrl:config.baseUrl, apiKey:'', clearKey:false,
      models, defaultModel:config.defaultModel || models[0] || '',
      embeddingDir:config.embeddingDir, rerankerDir:config.rerankerDir,
      enabledIds:props.libraries.filter(lib => lib.ai).map(lib => lib.id)
    }
    baseline.value = structuredClone(data)
    form.value = data
    await progress(true)
  })
}

function toggleAll() {
  form.value.enabledIds = allSelected.value ? [] : props.libraries.map(lib=>lib.id)
}
function invert() {
  const checked = new Set(form.value.enabledIds)
  form.value.enabledIds = props.libraries.filter(lib=>!checked.has(lib.id)).map(lib=>lib.id)
}
function clearModels() {
  form.value.models = []
  form.value.defaultModel = ''
}
function checkModel(probe) {
  perform(probe ? 'probe' : 'models', async () => {
    const {baseUrl, apiKey, defaultModel} = form.value
    const payload = {baseUrl:baseUrl.trim(), apiKey:apiKey.trim()}
    feedback.value = ''
    failed.value = false
    try {
      if (probe) {
        feedback.value = await request('aiProbe', {...payload,defaultModel:defaultModel.trim()})
      } else {
        const models = await request('aiModels',payload)
        if (!models.length) throw new Error('服务未返回模型，请手动填写模型 ID。')
        form.value.models = [...new Set(models)]
        if (!models.includes(defaultModel)) form.value.defaultModel = models[0]
        feedback.value = `已获取 ${form.value.models.length} 个模型`
      }
    } catch (e) {
      failed.value = true
      feedback.value = e.message
    }
  })
}

function pick(kind) {
  perform('pick', async () => {
    const path = await request('pick', {kind:'folder'})
    if (path) form.value[kind+'Dir'] = path
  })
}
function modelState(kind) {
  const path = form.value[kind+'Dir']
  if (downloading.value && download.value.kind===kind) return '下载中'
  if (!path) return '未选择'
  if (path !== original.value[kind+'Dir']) return '待保存'
  return original.value[kind+'Ready'] ? '已就绪' : '未找到'
}

async function progress(initial = false) {
  clearTimeout(timer)
  const token = ++progressToken
  try {
    const result = await request('modelProgress')
    if (closed || token !== progressToken || (initial && !result.busy)) return
    download.value = result
    if (result.busy) timer = setTimeout(progress, 750)
    else if (result.path && localModels.some(model => model.kind === result.kind)) {
      // The host already saved this directory. Leaving should not warn for it alone.
      const key = result.kind+'Dir'
      form.value[key] = original.value[key] = baseline.value[key] = result.path
      original.value[result.kind+'Ready'] = true
    }
  } catch (e) {
    if (closed || token !== progressToken) return
    error.value = e.message
    if (downloading.value) timer = setTimeout(progress, 2000)
  }
}
function startDownload(kind) {
  perform('download', async () => {
    await request('modelDownload', {kind})
    download.value = {kind, busy:true, status:'准备下载…'}
    await progress()
  })
}
function cancelDownload() {
  perform('cancel', async () => {
    await request('modelCancel')
    await progress()
  })
}
function save() {
  if (downloading.value) return
  perform('save', async () => {
    const config = form.value
    const defaultModel = config.defaultModel.trim()
    const models = [...new Set([defaultModel, ...config.models].filter(Boolean))]
    await request('aiSave', {
      ...config, enabledIds:[...config.enabledIds], models, defaultModel, apiKey:config.apiKey.trim(), baseUrl:config.baseUrl.trim(),
      embeddingDir:config.embeddingDir.trim(), rerankerDir:config.rerankerDir.trim()
    })
    emit('saved')
  })
}
</script>

<template>
  <form class="ai-editor" autocomplete="off" @submit.prevent="save">
    <header class="row">
      <button type="button" aria-label="返回应用设置" title="返回应用设置" class="icon" :disabled="!!busy" @click="emit('cancel')"><ArrowLeft/></button>
      <h1 class="grow">AI 配置</h1>
      <button v-if="form" type="submit" class="primary" :disabled="!!busy || downloading">{{busy==='save'?'正在保存…':'保存配置'}}</button>
      <button v-else-if="!busy" type="button" @click="load">重试</button>
    </header>
    <p v-if="error" class="error" role="alert">{{error}}</p>
    <p v-if="!form" class="hint">{{busy ? '正在读取 AI 配置…' : '无法读取配置。'}}</p>
    <fieldset v-else :disabled="!!busy">
      <section>
        <div class="row spread"><h2>星澜 · Astra</h2><small>仅支持 Responses API</small></div>
        <div class="connection-fields">
          <label>服务地址<input v-model="form.baseUrl" type="url" placeholder="https://…/v1" spellcheck="false" /></label>
          <div>
            <label for="ai-key">API Key</label>
            <div class="row key-input">
              <input id="ai-key" v-model="form.apiKey" class="grow" type="password" autocomplete="new-password" :disabled="form.clearKey"
                :placeholder="form.clearKey ? '保存后清除' : original.envKey ? '优先使用环境变量' : original.hasKey ? '已保存，留空沿用' : '输入服务密钥'" />
              <ToolMenu v-if="original.hasKey" label="密钥选项" :icon="Ellipsis" v-slot="{close}">
                <button class="flat" type="button" @click="form.clearKey=!form.clearKey; form.apiKey=''; close()">{{form.clearKey?'撤销清除':'清除已存密钥'}}</button>
              </ToolMenu>
            </div>
          </div>
        </div>
        <label class="model-label" for="model-id">默认模型</label>
        <div class="row">
          <ModelPicker v-model="form.defaultModel" :models="form.models" />
          <button type="button" class="icon" aria-label="刷新模型" title="刷新模型" :disabled="!form.baseUrl.trim() || form.clearKey" @click="checkModel(false)"><RefreshCw :class="{spin:busy==='models'}"/></button>
          <button v-if="form.models.length" type="button" class="icon" aria-label="清空模型列表" title="清空模型列表" @click="clearModels"><Trash2/></button>
          <button type="button" :disabled="!form.baseUrl.trim() || !form.defaultModel.trim() || form.clearKey" title="测试 Responses API 的工具调用" @click="checkModel(true)">
            <RefreshCw v-if="busy==='probe'" class="spin"/>{{busy==='probe'?'测试中…':'测试'}}
          </button>
        </div>
        <p v-if="feedback" class="hint probe-feedback" :class="{error:failed}" role="status">{{feedback}}</p>
        <p v-else-if="original.warning && !dirty" class="hint warning">{{original.warning}}</p>
        <p class="hint privacy">仅本机可提问。问题和相关文档片段会发送至所选服务。</p>
      </section>
      <section>
        <h2>本地语义搜索</h2>
        <div v-for="{kind,label,name} in localModels" :key="kind" class="local-model">
          <div class="row">
            <label :for="kind">{{label}}<small>{{name}}</small></label>
            <input :id="kind" v-model="form[kind+'Dir']" class="grow" placeholder="选择模型目录" :title="form[kind+'Dir']" :disabled="downloading && download.kind===kind" spellcheck="false"/>
            <button type="button" class="icon" :aria-label="'选择'+label+'目录'" :title="'选择'+label+'目录'" :disabled="downloading && download.kind===kind" @click="pick(kind)"><FolderOpen/></button>
            <button v-if="downloading && download.kind===kind" type="button" class="icon" aria-label="取消下载" title="取消下载" @click="cancelDownload"><X/></button>
            <button v-else type="button" class="icon" :aria-label="'下载'+label" :title="`下载 ${name}（约 2.3 GB）`" :disabled="downloading" @click="startDownload(kind)"><Download/></button>
            <span class="status" :class="{live:modelState(kind)==='已就绪'}">{{modelState(kind)}}</span>
          </div>
          <div v-if="download.kind===kind" role="status" class="hint">
            <div class="row"><span class="grow">{{download.status}}</span><span v-if="downloading">{{percent}}%</span></div>
            <template v-if="downloading">
              <progress max="100" :value="percent"/>
              <div class="row spread transfer">
                <span>{{bytes(download.downloaded)}} / {{download.total ? bytes(download.total) : '计算中…'}}</span>
                <span>{{bytes(download.speed)}}/s</span>
              </div>
            </template>
          </div>
        </div>
      </section>
      <section>
        <div class="row spread">
          <h2>启用 AI 的知识库 <span class="count">{{form.enabledIds.length}} / {{libraries.length}}</span></h2>
          <div v-if="libraries.length" class="row bulk">
            <button type="button" class="flat" @click="toggleAll">{{allSelected?'取消全选':'全选'}}</button>
            <button type="button" class="flat" @click="invert">反选</button>
          </div>
        </div>
        <div v-if="libraries.length" class="library-grid">
          <label v-for="lib in libraries" :key="lib.id" class="row">
            <input v-model="form.enabledIds" type="checkbox" :value="lib.id"/>
            <span class="truncate" :title="lib.name">{{lib.name}}</span>
          </label>
        </div>
        <p v-else class="hint">暂无知识库</p>
      </section>
    </fieldset>
  </form>
  <dialog ref="discard" class="confirmation" aria-labelledby="discard-title">
    <h2 id="discard-title">放弃未保存的更改？</h2>
    <p>离开页面后，本次修改的 AI 配置将丢失。</p>
    <div class="row end">
      <button autofocus @click="discard.close()">继续编辑</button>
      <button class="destructive" @click="discard.close(); onDiscard()">放弃更改</button>
    </div>
  </dialog>
</template>

<style scoped>
header { position:sticky; top:0; z-index:6; background:white; padding-block:8px; margin-top:-8px }
section { margin-top:14px }
section + section { border-top:1px solid var(--line); margin-top:18px; padding-top:16px }
.connection-fields,.library-grid { display:grid; grid-template-columns:repeat(2,minmax(0,1fr)); gap:10px 16px; margin-top:10px }
.key-input { gap:3px; margin-top:6px }
.model-label { display:block; margin:10px 0 6px }
.warning { color:#875418 }
.privacy,.probe-feedback,.warning { font-size:12px; overflow-wrap:anywhere }
.probe-feedback:not(.error) { color:#117351 }
.bulk,.local-model > .row { gap:5px }
.bulk button { padding:2px 6px; color:var(--accent) }
.transfer { font-size:12px; margin-top:4px; font-variant-numeric:tabular-nums }
.library-grid { grid-template-columns:repeat(auto-fit,minmax(175px,1fr)) }
.library-grid label { font-size:13px; font-weight:400; cursor:pointer; min-width:0 }
.local-model { margin-top:10px }
.local-model label { width:155px; flex:none; font-size:13px; font-weight:500 }
.local-model label small { display:block }
.local-model .hint { overflow-wrap:anywhere }
.local-model .status { margin-left:6px }
input[type=checkbox] { margin:0; width:15px; height:15px; flex:none; cursor:pointer; accent-color:var(--accent) }
progress { display:block; width:100%; height:7px; margin-top:5px; accent-color:var(--accent) }
</style>
