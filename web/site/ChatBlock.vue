<script setup>
import { computed, ref, onMounted, watch } from 'vue'
import { render, diagrams } from './markdown.js'

const props = defineProps({ text:String, incomplete:Boolean, dark:Boolean, sourceMap:Map })
const root = ref(null)
const html = computed(() => render(props.text, null, null, props.sourceMap).html)
function draw() {
  if (!props.incomplete) diagrams(root.value, props.dark)
}
onMounted(draw)
watch(() => [props.dark, props.incomplete, props.text], draw, { flush:'post' })
</script>

<template><div ref="root" v-html="html"></div></template>
