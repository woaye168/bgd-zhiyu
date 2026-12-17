<script setup>
import { computed, ref, watch } from 'vue'
import { Copy, Check, Trash2, Undo2, RotateCw, LoaderCircle, BookOpen, ChevronRight } from 'lucide-vue-next'
import { link } from './library.js'
import { copy } from './markdown.js'
import { splitStream } from './chat.js'
import ChatBlock from './ChatBlock.vue'

const props = defineProps({ item:Object, dark:Boolean, paths:Map, busy:Boolean, active:Boolean, elapsed:Number })
const emit = defineEmits(['remove','restore','retry','source'])
const parts = computed(() => splitStream(props.item.content))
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
      <div v-if="active || item.tools?.length || item.elapsed != null" class="progress">
        <button :disabled="!item.tools?.length" :aria-expanded="expanded" @click="expanded=!expanded">
          <LoaderCircle v-if="active" class="spin" :size="14"/>
          <span>{{active ? item.stage || '正在生成回答' : item.error ? '处理结束' : '处理完成'}}</span>
          <span v-if="item.tools?.length">· {{item.tools.length}} 次工具调用</span>
          <span>· {{active ? elapsed : item.elapsed}} 秒</span>
          <ChevronRight v-if="item.tools?.length" :size="14"/>
        </button>
        <div v-if="expanded && item.tools?.length" class="tools">
          <div v-for="tool in item.tools" :key="tool.id">
            <LoaderCircle v-if="active && tool.status==='running'" :size="13" class="spin"/>
            <Check v-else-if="tool.status==='done'" :size="13"/>
            <span>{{toolLabels[tool.name] || tool.name}}</span>
            {{tool.status==='running' && !active ? '已中止' : tool.summary || (tool.status==='running' ? '执行中…':'完成')}}
          </div>
        </div>
      </div>
      <div class="markdown">
        <ChatBlock v-for="part in parts" :key="part.start" :text="part.text" :incomplete="part.incomplete && active" :dark="dark"/>
      </div>
      <div v-if="item.error" role="status" class="notice">{{item.error}}</div>
      <div v-if="item.sources?.length" class="sources">
        <a v-for="(source,n) in item.sources" :key="n" :href="link(source.id,source.anchor)"
          :title="[paths.get(source.id),source.title].filter(Boolean).join(' · ')" @click="emit('source',$event)">
          <BookOpen :size="13"/><span>{{source.title}}</span>
        </a>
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
