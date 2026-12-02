<script setup lang="ts">
import type { Explanation } from './agent'

defineProps<{ explanation: Explanation }>()
</script>

<template>
  <div class="explain-card">
    <b>Почему так?</b>
    <p class="explain-summary">{{ explanation.summary }}</p>
    <ul v-if="explanation.steps.length" class="explain-steps">
      <li v-for="step in explanation.steps" :key="step.number">
        <span>{{ step.action }} — {{ step.result }}.</span>
      </li>
    </ul>
  </div>
</template>
