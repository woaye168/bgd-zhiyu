<script setup>
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { CircleAlert, Download, FolderOpen, RefreshCw, Sparkles, Wrench, X } from 'lucide-vue-next'
import { request } from './bridge.js'

const props = defineProps({ libraries: Array })
const emit = defineEmits(['cancel', 'saved'])
const dialog = ref(), original = ref(null), form = ref(null)
const busy = ref(''), error = ref(''), manual = ref(false), modelHint = ref('')
const probeMessage = ref(''), probeFailed = ref(false)
const localModels = [
  {kind:'embedding', label:'向量模型', name:'BGE-M3'},
  {kind:'reranker', label:'重排模型', name:'BGE-Reranker-v2-M3'}
]
const download = ref({busy:false}), downloaded = ref({})
const downloading = computed(() => download.value.busy)
const percent = computed(() => Math.min(100, Math.max(0, download.value.percent || 0)))
let timer, closed = false, progressToken = 0

watch(() => [form.value?.baseUrl, form.value?.apiKey, form.value?.defaultModel, form.value?.clearKey], () => {
  probeMessage.value = ''
})

function bytes(value) {
  const size = Math.max(0, Number(value) || 0)
  const unit = size >= 1e9 ? 3 : size >= 1e6 ? 2 : size >= 1e3 ? 1 : 0
  return `${Number((size / 1000 ** unit).toFixed(2))} ${['B','KB','MB','GB'][unit]}`
}

onMounted(() => { dialog.value.showModal(); load() })
onUnmounted(() => { closed = true; clearTimeout(timer) })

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
    const enabledIds = props.libraries.filter(lib => lib.ai).map(lib => lib.id)
    original.value = config
    const models = Array.from(new Set([config.defaultModel, ...config.models].filter(Boolean)))
    form.value = {
      baseUrl:config.baseUrl, apiKey:'', clearKey:false,
      models, defaultModel:config.defaultModel || models[0] || '',
      embeddingDir:config.embeddingDir, rerankerDir:config.rerankerDir, enabledIds
    }
    manual.value = !models.length
    await progress(true)
  })
}

function toggleMode() {
  manual.value = !manual.value
  if (!manual.value && !form.value.models.includes(form.value.defaultModel)) form.value.defaultModel = form.value.models[0]
}

function clearModels() {
  form.value.models = []
  form.value.defaultModel = ''
  manual.value = true
  modelHint.value = ''
}

function refreshModels() {
  perform('models', async () => {
    const {baseUrl, apiKey, defaultModel} = form.value
    const models = await request('aiModels', {baseUrl:baseUrl.trim(), apiKey:apiKey.trim()})
    if (!models.length) throw new Error('服务未返回模型，请手动填写模型 ID。')
    form.value.models = [...new Set(models)]
    if (!models.includes(defaultModel)) form.value.defaultModel = models[0]
    manual.value = false
    modelHint.value = `已获取 ${form.value.models.length} 个模型，可在问答面板切换。`
  })
}

function probe() {
  perform('probe', async () => {
    probeMessage.value = ''
    const {baseUrl, apiKey, defaultModel} = form.value
    try {
      probeMessage.value = await request('aiProbe', {
        baseUrl:baseUrl.trim(), apiKey:apiKey.trim(), defaultModel:defaultModel.trim()
      })
      probeFailed.value = false
    } catch (e) {
      probeMessage.value = e.message
      probeFailed.value = true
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
  if (!path) return '未选择'
  if (path === downloaded.value[kind]) return '已下载'
  if (path !== original.value[kind+'Dir']) return '待保存'
  return original.value[kind+'Ready'] ? '已就绪' : '未找到'
}

async function progress(initial = false) {
  clearTimeout(timer)
  const token = ++progressToken
  try {
    const result = await request('modelProgress')
    if (closed || token !== progressToken) return
    if (initial && !result.busy) return
    download.value = result
    if (result.busy) timer = setTimeout(progress, 750)
    else if (result.path && localModels.some(model => model.kind === result.kind)) {
      form.value[result.kind+'Dir'] = result.path
      downloaded.value[result.kind] = result.path
    }
  } catch (e) {
    if (closed || token !== progressToken) return
    error.value = e.message
    if (!closed && downloading.value) timer = setTimeout(progress, 2000)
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

function close() {
  if (!busy.value && !downloading.value) emit('cancel')
}
</script>

<template>
  <dialog ref="dialog" class="editor ai-editor" aria-labelledby="ai-heading" @cancel.prevent="close">
    <form autocomplete="off" @submit.prevent="save">
      <header class="row spread">
        <h2 id="ai-heading" class="row"><Sparkles/>AI 配置</h2>
        <button type="button" aria-label="关闭" class="icon" :disabled="!!busy || downloading" @click="close"><X/></button>
      </header>
      <div class="fields">
        <p v-if="!form" class="hint">{{busy ? '正在读取 AI 配置…' : '无法读取配置。'}}</p>
        <fieldset v-else :disabled="!!busy">
          <p v-if="original.warning" class="row warning"><CircleAlert/>{{original.warning}}</p>
          <h3>问答服务</h3>
          <p class="hint">提问时，会将问题和相关文档片段发给所选服务。仅在本机链接中提供问答。</p>
          <div class="connection-fields">
            <label>服务地址<input v-model="form.baseUrl" type="url" placeholder="https://…/v1" spellcheck="false" /></label>
            <label>API Key<input v-model="form.apiKey" type="password" autocomplete="new-password" :disabled="form.clearKey"
              :placeholder="form.clearKey ? '保存后清除' : original.hasKey ? '已保存，留空沿用' : '输入服务密钥'" /></label>
          </div>
          <div class="row spread key-options">
            <small>{{original.envKey ? '当前优先使用环境变量 ZHIYU_API_KEY。' : '兼容 OpenAI 接口。未配置时仍可阅读文档。'}}</small>
            <label v-if="original.hasKey" class="row"><input v-model="form.clearKey" type="checkbox" @change="form.apiKey=''"/>清除已存密钥</label>
          </div>
          <div class="row spread model-label">
            <label for="model-id">默认模型</label>
            <button v-if="form.models.length" type="button" class="flat" @click="clearModels">清空模型列表</button>
          </div>
          <div class="row">
            <input v-if="manual" id="model-id" v-model="form.defaultModel" class="grow" placeholder="手动填写模型 ID" spellcheck="false" />
            <select v-else id="model-id" v-model="form.defaultModel" class="grow">
              <option v-for="name in form.models" :key="name" :value="name">{{name}}</option>
            </select>
            <button v-if="form.models.length" type="button" class="flat" @click="toggleMode">{{manual?'从列表选择':'手动输入'}}</button>
            <button type="button" :disabled="!form.baseUrl.trim() || form.clearKey" @click="refreshModels"><RefreshCw :class="{spin:busy==='models'}"/>刷新模型</button>
          </div>
          <p v-if="modelHint" class="hint" role="status">{{modelHint}}</p>
          <div class="row probe">
            <small class="grow">问答模型必须支持工具调用，才能检索和读取文档。检测会向服务发送测试请求。</small>
            <button type="button" :disabled="!form.baseUrl.trim() || !form.defaultModel.trim() || form.clearKey" @click="probe">
              <RefreshCw v-if="busy==='probe'" class="spin"/><Wrench v-else/>{{busy==='probe'?'检测中…':'检测工具调用'}}
            </button>
          </div>
          <p v-if="probeMessage" class="hint probe-feedback" :class="{error:probeFailed}" role="status">{{probeMessage}}</p>

          <h3 class="divider">本地语义搜索</h3>
          <p class="hint">选择含模型和分词器的目录，或下载到本机。每个模型约 2.3 GB，无需 API Key。</p>
          <div v-for="{kind,label,name} in localModels" :key="kind" class="local-model">
            <div class="row">
              <label :for="kind">{{label}}</label><small>{{name}}</small>
              <span class="status" :class="{live:['已就绪','已下载'].includes(modelState(kind))}">{{modelState(kind)}}</span>
            </div>
            <div class="row">
              <input :id="kind" v-model="form[kind+'Dir']" class="grow" placeholder="选择模型目录" :disabled="downloading && download.kind===kind" spellcheck="false"/>
              <button type="button" :aria-label="'选择'+label+'目录'" :disabled="downloading && download.kind===kind" @click="pick(kind)"><FolderOpen/>选择目录</button>
              <button v-if="downloading && download.kind===kind" type="button" @click="cancelDownload"><X/>取消下载</button>
              <button v-else type="button" :aria-label="'下载'+label" :disabled="downloading" @click="startDownload(kind)"><Download/>下载</button>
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
              <span v-else-if="download.path">已自动设置模型目录。</span>
            </div>
          </div>

          <div class="row spread divider">
            <h3>启用 AI 的知识库 <span class="count">{{form.enabledIds.length}} / {{libraries.length}}</span></h3>
            <div v-if="libraries.length" class="row bulk">
              <button type="button" class="flat" :disabled="form.enabledIds.length===libraries.length" @click="form.enabledIds=libraries.map(lib=>lib.id)">全选</button>
              <button type="button" class="flat" :disabled="!form.enabledIds.length" @click="form.enabledIds=[]">全部取消</button>
            </div>
          </div>
          <p class="hint">勾选后使用以上设置，索引和问答范围按库隔离。取消勾选会关闭该库的 AI。</p>
          <div v-if="libraries.length" class="library-grid">
            <label v-for="lib in libraries" :key="lib.id" class="row">
              <input v-model="form.enabledIds" type="checkbox" :value="lib.id"/>
              <span class="truncate" :title="lib.name">{{lib.name}}</span>
            </label>
          </div>
          <p v-else class="hint">新建知识库默认开启 AI，可在知识库主页关闭。</p>
        </fieldset>
      </div>
      <footer class="row">
        <span v-if="error" class="grow error" role="alert">{{error}}</span>
        <span v-else class="grow hint">{{downloading?'请等待下载完成或取消下载。':form ? `已选择 ${form.enabledIds.length} 个知识库` : ''}}</span>
        <button type="button" :disabled="!!busy || downloading" @click="close">取消</button>
        <button v-if="form" type="submit" class="primary" :disabled="!!busy || downloading">{{busy==='save'?'正在保存…':'保存配置'}}</button>
        <button v-else type="button" :disabled="!!busy" @click="load">重试</button>
      </footer>
    </form>
  </dialog>
</template>

<style scoped>
.ai-editor { width: 690px }
.ai-editor h2 svg { color: var(--accent); width:21px; height:21px }
.warning { color:#875418; background:#fff6e3; border-radius:8px; padding:10px; margin-bottom:16px; overflow-wrap:anywhere }
.divider { border-top:1px solid var(--line); margin-top:20px; padding-top:17px }
.connection-fields,.library-grid { display:grid; grid-template-columns:minmax(0,1fr) minmax(0,1fr); gap:10px 16px; margin-top:12px }
.key-options { margin-top:6px }
.model-label { margin:12px 0 6px }
.model-label button { padding:0; font-size:12px; color:var(--muted) }
.probe { margin-top:12px; gap:20px }
.probe-feedback { overflow-wrap:anywhere }
.probe-feedback:not(.error) { color:#117351 }
.bulk { gap:0 }
.bulk button { padding:2px 6px; color:var(--accent) }
.transfer { font-size:12px; margin-top:4px; font-variant-numeric:tabular-nums }
.key-options label,.library-grid label { font-size:13px; font-weight:400; cursor:pointer; min-width:0 }
.local-model { margin-top:12px }
.local-model > .row + .row { margin-top:5px }
.local-model .hint { overflow-wrap:anywhere }
input[type=checkbox] { margin:0; width:15px; height:15px; flex:none; cursor:pointer; accent-color:var(--accent) }
select { font:inherit; font-size:13px; border-radius:6px; border:1px solid #d7d8e1; padding:7px; background:white }
progress { display:block; width:100%; height:7px; margin-top:5px; accent-color:var(--accent) }
footer .hint { margin:0 }
</style>
