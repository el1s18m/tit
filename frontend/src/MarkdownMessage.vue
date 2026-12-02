<script lang="ts">
import MarkdownIt from 'markdown-it'

// The assistant never links out: links, autolinks and images are not rendered at all.
const markdown = new MarkdownIt({ html: false, breaks: true, linkify: false }).disable(['image', 'link', 'autolink'])
markdown.validateLink = () => false
</script>

<script setup lang="ts">
defineProps<{ text: string }>()
</script>

<template>
  <div class="markdown-message" v-html="markdown.render(text)" />
</template>

<style scoped>
.markdown-message { min-width: 0; max-width: 100%; overflow-x: auto; overflow-wrap: anywhere; white-space: normal; }
.markdown-message :deep(> :first-child) { margin-top: 0; }
.markdown-message :deep(> :last-child) { margin-bottom: 0; }
.markdown-message :deep(ul), .markdown-message :deep(ol) { padding-inline-start: 1.5em; }
.markdown-message :deep(pre) { overflow-x: auto; padding: .6em; background: #f2f6f5; }
.markdown-message :deep(th), .markdown-message :deep(td) { padding: .3em .5em; border: 1px solid #d6e0de; }
.markdown-message :deep(table) { border-collapse: collapse; }
</style>
