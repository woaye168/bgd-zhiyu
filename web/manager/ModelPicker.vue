<script setup>
import { computed, nextTick, ref } from 'vue'
import { Check, ChevronDown } from 'lucide-vue-next'

const props = defineProps({ models:Array })
const value = defineModel({ type:String, required:true })
const open = ref(false), filtering = ref(false), index = ref(-1), input = ref()
const options = computed(() => {
  const query = filtering.value ? value.value.trim().toLowerCase() : ''
  return props.models.filter(name => name.toLowerCase().includes(query))
})

function expand(filter = false) {
  filtering.value = filter
  open.value = true
  index.value = -1
}
function select(name) {
  value.value = name
  open.value = false
}
function keys(e) {
  if (e.isComposing) return
  if (['ArrowUp','ArrowDown'].includes(e.key)) {
    e.preventDefault()
    if (!open.value) expand()
    const length = options.value.length
    if (!length) return
    const step = e.key==='ArrowDown' ? 1 : -1
    index.value = (Math.max(step===1 ? -1 : 0,index.value)+step+length)%length
    nextTick(() => document.getElementById(`model-${index.value}`)?.scrollIntoView({block:'nearest'}))
  } else if (e.key==='Enter') {
    e.preventDefault()
    select(open.value && index.value>=0 ? options.value[index.value] : value.value)
  } else if (e.key==='Escape' && open.value) {
    e.stopPropagation()
    open.value = false
  }
}
</script>

<template>
  <div class="picker grow">
    <input id="model-id" ref="input" v-model="value" type="text" spellcheck="false" autocomplete="off"
      role="combobox" aria-autocomplete="list" :aria-expanded="open && !!models.length" aria-controls="model-options"
      :aria-activedescendant="open && index>=0 ? `model-${index}` : null" placeholder="搜索或输入模型 ID"
      @focus="expand(); input.select()" @click="!open && expand()" @input="expand(true)" @blur="open=false" @keydown="keys"/>
    <button v-if="models.length" type="button" class="icon" tabindex="-1" title="查看模型列表" aria-label="查看模型列表"
      @mousedown.prevent @click="open ? open=false : (input.focus(),expand())"><ChevronDown/></button>
    <div v-if="open && models.length" id="model-options" role="listbox">
      <div v-for="(name,i) in options" :id="`model-${i}`" :key="name" role="option" :aria-selected="name===value" class="row" :class="{active:i===index}"
        @mousedown.prevent @click="select(name)"><span class="grow truncate" :title="name">{{name}}</span><Check v-if="name===value"/></div>
      <small v-if="!options.length">将使用手动填写的模型 ID</small>
    </div>
  </div>
</template>

<style scoped>
.picker { position:relative }
input { padding-right:34px }
.icon { position:absolute; top:2px; right:2px }
[role=listbox] { position:absolute; top:calc(100% + 4px); left:0; width:100%; padding:4px; z-index:4; background:white; max-height:190px; overflow:auto; border-radius:9px; border:1px solid var(--line); box-shadow:0 6px 24px #2530551f }
[role=option],small { border-radius:5px; font-size:13px; padding:6px 9px; cursor:pointer }
[role=option]:hover,.active { background:#f1f0ff }
[aria-selected=true] { color:var(--accent) }
small { display:block; cursor:default }
</style>
