<script setup>
import { computed, ref, watch } from 'vue'
import { Bold, Braces, Code, Italic, Link2, List, ListChecks, ListOrdered, Quote, Redo2, Strikethrough, Table, Undo2, X } from 'lucide-vue-next'
import { safeAddress, taskBlocked } from './markdown.js'
import { protectedTaskRanges } from './hybrid.js'
import { formatSource } from './source.js'

const props = defineProps({editor:Object,source:Object,disabled:Boolean})
const link = ref(), href = ref(''), label = ref(''), linkError = ref('')
const heading = computed(() => props.editor?.getAttributes('heading').level || 0)
const sourceBlocked=ref(false)
let checkSource
watch(()=>props.source,(input,old,onCleanup)=>{
  if (!input) return
  let text,ranges,timer
  function check() {
    clearTimeout(timer)
    if (text!==input.value) {
      text=input.value
      ranges=protectedTaskRanges(text)
    }
    const {selectionStart:start,selectionEnd:end}=input
    sourceBlocked.value=ranges.some(([from,to])=>start<to && (start===end?start>=from:end>from))
    return sourceBlocked.value
  }
  function update() {
    // Coalesce typing in long documents. A toolbar click always checks synchronously.
    if (text===input.value || input.value.length<50000) return check()
    clearTimeout(timer)
    timer=setTimeout(check,120)
  }
  checkSource=check
  check()
  input.addEventListener('selectionchange',update)
  input.addEventListener('input',update)
  onCleanup(()=>{
    clearTimeout(timer)
    checkSource=undefined
    input.removeEventListener('selectionchange',update)
    input.removeEventListener('input',update)
  })
},{flush:'post'})
const buttons = [
  [Bold, '加粗', 'bold', 'toggleBold'], [Italic, '斜体', 'italic','toggleItalic'],
  [Strikethrough,'删除线','strike','toggleStrike'], [Code,'行内代码','code','toggleCode'],
  [List, '无序列表','bulletList','toggleBulletList'],[ListOrdered,'有序列表','orderedList','toggleOrderedList'],
  [Quote,'引用','blockquote','toggleBlockquote'],[Braces,'代码块','codeBlock','toggleCodeBlock']
]
const tableActions = [['增加行','addRowAfter'],['增加列','addColumnAfter'],['删除行','deleteRow'],['删除列','deleteColumn'],['删除表格','deleteTable']]
function run(mark,command,options) {
  if (props.editor) props.editor.chain().focus()[command](options).run()
  else if (mark!=='taskList' || !checkSource?.()) formatSource(props.source,mark,options)
}
function setHeading(event) {
  const level=Number(event.target.value)
  if (!props.editor) {
    formatSource(props.source,'heading',level)
    event.target.value='0'
  } else if (level) props.editor.chain().focus().setHeading({level}).run()
  else props.editor.chain().focus().setParagraph().run()
}
function editLink() {
  const editor = props.editor
  href.value=editor?.getAttributes('link').href || ''
  if (editor) {
    if (href.value) editor.commands.extendMarkRange('link')
    const {from,to}=editor.state.selection
    label.value=editor.state.doc.textBetween(from,to,' ')
  } else {
    const area=props.source
    label.value=area.value.slice(area.selectionStart,area.selectionEnd)
  }
  linkError.value=''
  link.value.showModal()
}
function applyLink() {
  const url=href.value.trim()
  if (!safeAddress(url)) {linkError.value='请填写有效的网页、邮箱或相对路径，空格请使用 %20。'; return}
  const editor=props.editor
  const text = label.value || url
  link.value.close()
  if (!editor) return formatSource(props.source,'link',{label:text,href:url})
  const {from,to}=editor.state.selection
  if (editor.state.doc.textBetween(from,to,' ')===text) editor.chain().focus().setLink({href:url}).run()
  else editor.chain().focus().insertContent({type:'text', text, marks:[{type:'link',attrs:{href:url}}]}).run()
}
</script>

<template>
  <fieldset class="toolbox" :disabled="disabled" @mousedown="e=>{ if(e.target.closest('button')) e.preventDefault() }">
    <button title="撤销" aria-label="撤销" :disabled="!!editor && !editor.can().undo()" @click="run('undo','undo')"><Undo2/></button>
    <button title="重做" aria-label="重做" :disabled="!!editor && !editor.can().redo()" @click="run('redo','redo')"><Redo2/></button>
    <i/>
    <select aria-label="标题层级" :value="heading" @change="setHeading">
      <option value="0">正文</option>
      <option v-for="n in 6" :key="n" :value="n">标题 {{n}}</option>
    </select>
    <i/>
    <button v-for="[icon,title,mark,command] in buttons" :key="title" :title="title" :aria-label="title" :aria-pressed="editor?.isActive(mark)" @click="run(mark,command)"><component :is="icon"/></button>
    <i/>
    <button title="链接" aria-label="链接" :aria-pressed="editor?.isActive('link')" @click="editLink"><Link2/></button>
    <button title="插入表格" aria-label="插入表格" :disabled="editor?.isActive('table')" @click="run('table','insertTable',{rows:3,cols:3,withHeaderRow:true})"><Table/></button>
    <button title="任务列表" aria-label="任务列表" :aria-pressed="editor?.isActive('taskList')" :disabled="editor ? taskBlocked(editor.state) : sourceBlocked" @click="run('taskList','toggleTaskList')"><ListChecks/></button>
    <div class="table-actions" v-if="editor?.isActive('table')">
      <button v-for="[name,cmd] in tableActions" :key="cmd" @click="editor.chain().focus()[cmd]().run()">{{name}}</button>
    </div>
  </fieldset>
  <dialog ref="link" aria-label="设置链接">
    <form @submit.prevent="applyLink">
      <div class="dialog-title"><strong>设置链接</strong><button type="button" @click="link.close()"><X/></button></div>
      <label>显示文字<input v-model="label" placeholder="默认显示链接地址"/></label>
      <label>链接地址<input v-model="href" required autofocus placeholder="https:// 或相对路径"/></label>
      <p class="danger" v-if="linkError">{{linkError}}</p>
      <div class="actions">
        <button type="button" v-if="editor?.isActive('link')" @click="link.close();editor.chain().focus().unsetLink().run()">移除链接</button>
        <span class="spacer"></span>
        <button type="button" class="bordered" @click="link.close()">取消</button>
        <button class="primary" type="submit">确定</button>
      </div>
    </form>
  </dialog>
</template>
