<script setup>
import { computed, ref, watch } from 'vue'
import { Copy, Check, Trash2, Undo2, RotateCw, LoaderCircle, BookOpen, ChevronRight } from 'lucide-vue-next'
import { link } from './library.js'
import { copy } from './markdown.js'
import { splitStream, sourceGroups } from './chat.js'
import ChatBlock from './ChatBlock.vue'

const props = defineProps({ item:Object, dark:Boolean, paths:Map, busy:Boolean, active:Boolean, elapsed:Number })
const emit = defineEmits(['remove','restore','retry','source'])
const parts = computed(() => splitStream(props.item.content))
const refs = computed(() => sourceGroups(props.item,props.paths))
const visible = ref(new Set())
function toggle(name) {
  if (!visible.value.delete(name)) visible.value.add(name)
}
function duration(ms) {
  return ms < 1000 ? `${Math.round(ms)} 毫秒` : `${Number((ms/1000).toFixed(2))} 秒`
}
const details = computed(() => {
  const m = props.item.metrics || {}
  const values = [ ['总耗时',m.totalMs,true], ['首次输出',m.firstTextMs,true], ['模型请求',m.requests],
    ['工具调用',m.tools], ['向量化',m.embeddingMs,true], ['重排序',m.rerankMs,true],
    ['输入 Token',m.inputTokens], ['输出 Token',m.outputTokens], ['缓存命中 Token',m.cachedTokens] ]
    .filter(([,value]) => Number.isFinite(value))
    .map(([name,value,time]) => [name,time ? duration(value) : value.toLocaleString('zh-CN')])
  // Counters are summed across all model calls for this answer, including tool rounds.
  if (Number.isFinite(m.inputTokens) && Number.isFinite(m.cachedTokens) && m.cachedTokens >= 0 && m.cachedTokens <= m.inputTokens) {
    values.push(['缓存未命中 Token',(m.inputTokens-m.cachedTokens).toLocaleString('zh-CN')])
    if (m.inputTokens>0) values.push(['缓存命中率',(m.cachedTokens/m.inputTokens).toLocaleString('zh-CN',{style:'percent',maximumFractionDigits:2})])
  }
  return values
})
const feedback = ref('')
let timeout
async function copyMessage() {
  try { await copy(props.item.content); feedback.value = '已复制' }
  catch { feedback.value = '复制失败' }
  clearTimeout(timeout)
  timeout = setTimeout(() => feedback.value = '', 1600)
}
const expanded = ref(props.active)
watch(() => props.active, active => { expanded.value = active })
const toolLabels = { search_docs:'搜索文档', get_doc:'读取文档', list_sources:'查看文档源' }
</script>

<template>
  <div class="message" :class="item.role">
    <div v-if="item.role==='user'" class="question">{{item.content}}</div>
    <template v-else>
      <div v-if="active || item.tools?.length || item.elapsed != null || details.length" class="progress">
        <button :disabled="!item.tools?.length && !details.length" :aria-expanded="expanded" @click="expanded=!expanded">
          <LoaderCircle v-if="active" class="spin" :size="14"/>
          <span>{{active ? item.stage || '正在生成回答' : item.error ? '处理结束' : '处理完成'}}</span>
          <span v-if="item.tools?.length">· {{item.tools.length}} 次工具调用</span>
          <span v-if="active || item.elapsed != null || item.metrics?.totalMs != null">· {{active ? `${elapsed} 秒` : duration(item.metrics?.totalMs ?? item.elapsed * 1000)}}</span>
          <ChevronRight v-if="item.tools?.length || details.length" :size="14"/>
        </button>
        <dl v-if="expanded && details.length" class="metrics">
          <template v-for="[name,value] in details" :key="name"><dt>{{name}}</dt><dd>{{value}}</dd></template>
        </dl>
        <div v-if="expanded && item.tools?.length" class="tools">
          <div v-for="tool in item.tools" :key="tool.id">
            <LoaderCircle v-if="active && tool.status==='running'" :size="13" class="spin"/>
            <Check v-else-if="tool.status==='done'" :size="13"/>
            <span>{{toolLabels[tool.name] || tool.name}}</span>
            {{tool.status==='running' && !active ? '已中止' : tool.summary || (tool.status==='running' ? '执行中…':'完成')}}
            <span v-if="tool.elapsedMs != null">{{duration(tool.elapsedMs)}}</span>
          </div>
        </div>
      </div>
      <div class="markdown" @click="e => { if (e.target.closest('.citation')) emit('source',e) }">
        <ChatBlock v-for="part in parts" :key="part.start" :text="part.text" :incomplete="part.incomplete && active" :dark="dark"
          :source-map="!part.code && refs.sourceMap.size ? refs.sourceMap : null"/>
      </div>
      <div v-if="item.error" role="status" class="notice">{{item.error}}</div>
      <div v-for="group in refs.groups" :key="group.name" class="references">
        <button :aria-expanded="visible.has(group.name)" @click="toggle(group.name)">
          <BookOpen :size="13"/>{{group.name}} · {{group.documents}} 篇文档 · {{group.entries.length}} 处<ChevronRight :size="14"/>
        </button>
        <div class="fold" :class="{shown:visible.has(group.name)}" :inert="!visible.has(group.name)">
          <div><div class="sources">
            <a v-for="source in group.entries" :key="source.key" :href="link(source.id,source.anchor)"
              :title="source.detail" @click="emit('source',$event)">
              <BookOpen :size="13"/>{{source.label}}<span>{{source.title}}</span>
            </a>
          </div></div>
        </div>
      </div>
    </template>
    <div class="actions">
      <button v-if="item.content" title="复制" @click="copyMessage"><Copy :size="14"/>{{feedback}}</button>
      <template v-if="item.role==='user'">
        <button title="退回到输入框" :disabled="busy" @click="emit('restore')"><Undo2 :size="14"/></button>
        <button title="删除该条及后续消息" :disabled="busy" @click="emit('remove')"><Trash2 :size="14"/></button>
      </template>
      <button v-else-if="!active" title="重试" :disabled="busy" @click="emit('retry')"><RotateCw :size="14"/></button>
    </div>
  </div>
</template>
