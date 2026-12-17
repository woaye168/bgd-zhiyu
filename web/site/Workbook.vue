<script setup>
import { computed, nextTick, ref, shallowRef, watch } from 'vue'
import { ArrowLeft, ArrowRight, Copy } from 'lucide-vue-next'
import { link, request } from './library.js'
import { copy } from './markdown.js'

const props = defineProps({ page:Object, hash:String, revision:String })
const sheets = computed(() => props.page.sheets || [])
const target = computed(() => /^x-(\d+)(?:-(?:(\d+)|p(\d+)))?$/.exec(props.hash))
const sheet = computed(() => Number(target.value?.[1] || 0))
const line = computed(() => Number(target.value?.[2] || 0))
const limit = 150
const data = shallowRef(null), pending = ref(false), error = ref(''), grid = ref(null)
const feedback = ref(''), locate = ref('')
const columns = computed(() => Math.max(0,...(data.value?.rows || []).map(row => row.cells.length)))
const last = computed(() => data.value ? data.value.offset + data.value.rows.length : 0)
function column(number) {
  let label = ''
  while (number) {
    number--
    label = String.fromCharCode(65 + number % 26) + label
    number = Math.floor(number / 26)
  }
  return label
}
function address(index, row) { return link(props.page.id, row ? `x-${index}-${row}` : `x-${index}`) }
function goToRow() {
  if (Number.isInteger(+locate.value) && +locate.value > 0) {
    if (+locate.value === line.value) focusRow()
    else location.hash = `x-${sheet.value}-${+locate.value}`
  }
}
function focusRow() {
  const target = grid.value?.querySelector('tr.target')
  if (target) target.scrollIntoView({block:'center',inline:'nearest'})
  else if (grid.value) grid.value.scrollTop = 0
}
async function copyCell(value, name) {
  try { await copy(value); feedback.value = `已复制 ${name}` }
  catch { feedback.value = '复制失败，请选择文字手动复制' }
}
const offset = computed(() => Number(target.value?.[3] || 0))
function turn(next) {
  location.hash = `x-${sheet.value}-p${Math.max(0,next)}`
}
watch([() => props.page.id, sheet, line, offset, () => props.revision], async (_, previous, cleanup) => {
  const controller = new AbortController()
  cleanup(() => controller.abort())
  const { signal } = controller
  locate.value = line.value || ''
  feedback.value = error.value = ''
  if (!sheets.value[sheet.value]) {
    error.value = sheets.value.length ? '找不到指定的工作表，请切换到其他工作表。' : '没有可读取的工作表。'
    pending.value = false
    return
  }
  pending.value = true
  const params = new URLSearchParams({id:props.page.id,sheet:sheet.value,offset:offset.value,limit})
  if (line.value) params.set('row',line.value)
  try {
    let response
    try { response = await request('/api/sheet?' + params,signal) }
    catch (e) {
      if (e.status !== 404 || !line.value || signal.aborted) throw e
      // Missing row numbers are common in sparse sheets. Keep the table usable.
      params.delete('row')
      response = await request('/api/sheet?' + params,signal)
    }
    const payload = await response.json()
    if (signal.aborted) return
    data.value = payload
    pending.value = false
    if (line.value && !payload.rows.some(row => row.number === line.value)) {
      feedback.value = `未找到第 ${line.value} 行，该行可能为空或已移除。`
    }
    await nextTick()
    if (!signal.aborted) focusRow()
  } catch (e) {
    if (!signal.aborted) { pending.value = false; error.value = e.message }
  }
}, { immediate:true })
</script>

<template>
  <section class="workbook">
    <h1>{{page.title}}</h1>
    <div class="tabs" aria-label="工作表">
      <a v-for="(entry,i) in sheets" :key="i" :href="address(i)" :aria-current="sheet===i?'page':undefined">
        {{entry.name}} <small>{{entry.count}}</small>
      </a>
    </div>
    <div v-if="error" role="alert">{{error}}</div>
    <p v-else-if="pending">正在读取工作表…</p>
    <template v-else-if="data">
      <div class="sheet-tools">
        <div class="pager">
          <button title="上一页" :disabled="!data.offset" @click="turn(data.offset-limit)"><ArrowLeft :size="16"/></button>
          {{data.total ? data.offset + 1 : 0}} – {{last}} / {{data.total}} 行
          <button title="下一页" :disabled="last>=data.total" @click="turn(last)"><ArrowRight :size="16"/></button>
        </div>
        <form @submit.prevent="goToRow">
          <input v-model="locate" type="number" min="1" max="1048576" required aria-label="工作表行号" placeholder="原行号"/>
          <button>定位</button>
        </form>
      </div>
      <div role="status" class="feedback"><Copy :size="13"/> {{feedback || '点击单元格复制内容'}}</div>
      <div v-if="data.rows.length" ref="grid" class="table-wrap sheet-grid">
        <table :aria-label="sheets[sheet].name">
          <thead><tr><th>行号</th><th v-for="n in columns" :key="n" scope="col">{{column(n)}}</th></tr></thead>
          <tbody>
            <tr v-for="row in data.rows" :key="row.number" :id="`x-${sheet}-${row.number}`" :class="{target:line===row.number}">
              <th scope="row"><a :href="address(sheet,row.number)" title="定位到该行">{{row.number}}</a></th>
              <td v-for="(cell,n) in row.cells" :key="n">
                <button :title="'复制 ' + column(n+1) + row.number" @click="copyCell(cell,column(n+1)+row.number)">{{cell}}</button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <p v-else>此工作表为空。</p>
    </template>
  </section>
</template>

<style scoped>
.workbook { min-width:0 }
.tabs,.sheet-tools,.pager,form,.feedback { display:flex; align-items:center; gap:8px; font-size:14px }
.tabs { overflow:auto; white-space:nowrap; border-bottom:1px solid var(--line); margin-bottom:16px }
.tabs a { padding:8px 12px; border-bottom:2px solid transparent }
.tabs a[aria-current] { color:var(--accent); border-color:currentColor; font-weight:600 }
.tabs small { color:var(--muted); margin-left:4px }
.sheet-tools { justify-content:space-between; flex-wrap:wrap; color:var(--muted) }
.sheet-tools button, input { padding:4px 10px; border-radius:7px; border:1px solid var(--line); background:var(--bg) }
.sheet-tools button:disabled { opacity:.4 }
input { width:105px }
.feedback { margin-top:10px; font-size:12px; color:var(--muted) }
.sheet-grid { max-height:60dvh; margin-top:12px; scroll-padding-top:40px }
th { position:sticky; font-size:12px; color:var(--muted); font-weight:500; text-align:center; z-index:1 }
thead th { top:0 }
th:first-child { left:0; white-space:nowrap }
thead th:first-child { z-index:2 }
td { padding:0; min-width:92px; max-width:min(65vw,490px) }
td button { padding:8px 12px; display:block; width:100%; min-height:38px; text-align:left; white-space:pre-wrap; overflow-wrap:anywhere }
td button:hover,td button:focus-visible { background:var(--tint); outline:1px solid var(--accent); outline-offset:-1px }
.target,.target th { background:var(--tint) !important }
.target th { color:var(--accent); font-weight:bold }
</style>
