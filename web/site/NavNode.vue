<script setup>
import { ref, watch } from 'vue'
import { ChevronRight, FileText, Folder, Table2 } from 'lucide-vue-next'
import { link } from './library.js'

const props = defineProps({ node: Object, current: String, parents: Array, root: Boolean })
const expanded = ref(props.root)
watch(() => props.parents, parents => {
  if (parents.includes(props.node)) expanded.value = true
}, { immediate: true })
</script>

<template>
  <div class="branch" :class="{root}">
    <div class="row" :class="{ chosen: node.doc && current === node.doc.id }">
      <component :is="node.children ? Folder : /\.(xlsx|csv)$/i.test(node.doc.path) ? Table2 : FileText" :size="15"/>
      <a v-if="node.doc" :href="link(node.doc.id)" :title="node.doc.path">{{ node.name }}</a>
      <button v-else class="label" :title="node.name" @click="expanded = !expanded">{{ node.name }}</button>
      <button v-if="node.children?.length" class="arrow" :aria-expanded="expanded" :aria-label="(expanded ? '收起' : '展开') + node.name" @click="expanded = !expanded"><ChevronRight :size="14"/></button>
    </div>
    <div v-if="expanded && node.children?.length" class="branches">
      <NavNode v-for="child in node.children" :key="child.doc?.id || child.name" :node="child" :current="current" :parents="parents"/>
    </div>
  </div>
</template>
