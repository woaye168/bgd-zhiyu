<script setup>
import { onMounted, onUnmounted, ref } from 'vue'

defineProps(['label','icon'])
const root = ref(), trigger = ref(), open = ref(false)
function outside(event) {
  if (!root.value?.contains(event.target)) open.value = false
}
function close() {
  open.value = false
  trigger.value.focus()
}
onMounted(() => {
  document.addEventListener('pointerdown',outside)
  document.addEventListener('focusin',outside)
})
onUnmounted(() => {
  document.removeEventListener('pointerdown',outside)
  document.removeEventListener('focusin',outside)
})
</script>

<template>
  <div ref="root" class="tool-menu" @keydown.esc.stop="close">
    <button type="button" class="icon" ref="trigger" :title="label" :aria-label="label" :aria-expanded="open" @click="open=!open">
      <component :is="icon"/>
    </button>
    <div v-if="open" class="panel" :aria-label="label" role="group"><slot :close="close"/></div>
  </div>
</template>

<style scoped>
.tool-menu { position:relative; flex:none }
.panel { position:absolute; right:0; top:calc(100% + 5px); width:max-content; max-width:300px; padding:9px; z-index:5; border:1px solid var(--line); background:white; border-radius:10px; box-shadow:0 6px 30px #2530551f }
button[aria-expanded=true] { color:var(--accent); background:#ededfa }
</style>
