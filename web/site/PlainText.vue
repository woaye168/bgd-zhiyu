<script setup>
import { computed, ref, watch, nextTick } from 'vue'
import { link } from './library.js'

const props = defineProps({ page:Object, hash:String, text:String })
const lines = computed(() => props.text.split(/\r\n?|\n/))
const line = computed(() => Number(/^t-(\d+)$/.exec(props.hash)?.[1] || 0))
const start = ref(0), end = ref(0)
const limit = 1000
watch([line, lines], async () => {
  const target = line.value <= lines.value.length ? Math.max(0,line.value-1) : 0
  start.value = Math.max(0,target - limit/2)
  end.value = Math.min(lines.value.length,start.value+limit)
  await nextTick()
  if (line.value) document.getElementById('t-'+line.value)?.scrollIntoView({block:'center'})
}, {immediate:true})
</script>

<template>
  <section class="txt">
    <h1>{{page.title}}</h1>
    <p v-if="line > lines.length" role="status">第 {{line}} 行不存在，文档可能已更新。</p>
    <button v-if="start" class="more" @click="start=Math.max(0,start-limit)">加载前文</button>
    <div v-for="(value,i) in lines.slice(start,end)" :key="start+i" :id="`t-${start+i+1}`" :class="{target:line===start+i+1}">
      <a :href="link(page.id,'t-'+(start+i+1))" :title="`第 ${start+i+1} 行`">{{start+i+1}}</a><span>{{value}}</span>
    </div>
    <button v-if="end<lines.length" class="more" @click="end=Math.min(lines.length,end+limit)">加载后文（{{end}} / {{lines.length}} 行）</button>
  </section>
</template>

<style scoped>
.txt>div { display:flex; line-height:1.9; scroll-margin-top:calc(var(--head) + 18px) }
.txt span { white-space:pre-wrap; overflow-wrap:anywhere; min-width:0 }
.txt a { width:7ch; margin-right:16px; flex:none; text-align:right; user-select:none; color:var(--muted); font:13px/2.2 monospace }
.txt a:hover { color:var(--accent) }
.target { background:var(--tint); border-radius:5px }
.more { padding:14px }
</style>
