<script setup>
import { onMounted, ref } from 'vue'
import { Minus, Plus, X } from 'lucide-vue-next'
import { copy } from './markdown.js'

const props = defineProps({ media: Element })
defineEmits(['close'])
const holder = ref(null)
const scale = ref(1), x = ref(0), y = ref(0)
const svg = props.media.matches('svg')
const message = ref('')
let drag
onMounted(() => {
  const clone = props.media.cloneNode(true)
  if (svg) {
    clone.style.maxWidth = 'none'
    clone.setAttribute('width', '100%')
    clone.setAttribute('height', '100%')
  }
  holder.value.append(clone)
})
function zoom(delta) { scale.value = Math.min(12, Math.max(.15, scale.value * (delta > 0 ? 1.18 : 1/1.18))) }
function down(event) {
  drag = [event.clientX - x.value, event.clientY - y.value]
  event.currentTarget.setPointerCapture(event.pointerId)
}
function move(event) {
  if (drag) { x.value = event.clientX - drag[0]; y.value = event.clientY - drag[1] }
}
function download(url, filename) {
  const a = document.createElement('a')
  a.href = url
  a.download = filename
  a.click()
}
async function exportFile(format) {
  const clone = props.media.cloneNode(true)
  const box = clone.viewBox.baseVal
  const size = Math.min(3, 6000 / Math.max(box.width, box.height))
  clone.style.maxWidth = 'none'
  clone.setAttribute('width', Math.ceil(box.width * size))
  clone.setAttribute('height', Math.ceil(box.height * size))
  const xml = new XMLSerializer().serializeToString(clone)
  const url = URL.createObjectURL(new Blob([xml], { type: 'image/svg+xml' }))
  try {
    if (format === 'svg') return download(url, 'diagram.svg')
    const image = new Image()
    image.src = url
    await image.decode()
    const canvas = document.createElement('canvas')
    canvas.width = image.width
    canvas.height = image.height
    const ctx = canvas.getContext('2d')
    ctx.fillStyle = getComputedStyle(document.body).backgroundColor
    ctx.fillRect(0, 0, image.width, image.height)
    ctx.drawImage(image, 0, 0)
    download(canvas.toDataURL(), 'diagram.png')
  } catch { message.value = '导出失败' }
  finally { setTimeout(() => URL.revokeObjectURL(url), 3000) }
}
async function source() {
  try { await copy(props.media.parentElement.dataset.text); message.value = '已复制' }
  catch { message.value = '复制失败' }
}
</script>

<template>
  <section class="viewer" role="dialog" aria-label="图片预览">
    <div class="controls">
      <button aria-label="缩小" @click="zoom(-1)"><Minus :size="18"/></button>
      <button title="还原" @click="scale=1; x=y=0">{{ Math.round(scale*100) }}%</button>
      <button aria-label="放大" @click="zoom(1)"><Plus :size="18"/></button>
      <template v-if="svg">
        <button @click="source">复制源码</button><button @click="exportFile('svg')">SVG</button><button @click="exportFile('png')">PNG</button>{{message}}
      </template>
      <button aria-label="关闭" @click="$emit('close')"><X :size="19"/></button>
    </div>
    <div class="stage" @wheel.prevent="zoom(-$event.deltaY)" @pointerdown="down" @pointermove="move" @lostpointercapture="drag=null" @dragstart.prevent>
      <div ref="holder" :style="{ transform: `translate(${x}px,${y}px) scale(${scale})` }"></div>
    </div>
  </section>
</template>

<style scoped>
.viewer { position:fixed; inset:0; background:var(--bg); z-index:100 }
.controls { display:flex; align-items:center; justify-content:center; height:56px; gap:3px; font-size:13px }
.controls button { padding:6px; border-radius:6px }
.controls button:hover { background:var(--soft) }
.stage { height:calc(100dvh - 56px); overflow:hidden; cursor:grab; touch-action:none }
.stage>div { height:100%; display:grid; place-items:center; pointer-events:none }
.stage :deep(img) { max-width:95vw; max-height:85dvh }
</style>
