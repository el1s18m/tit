<script setup lang="ts">
import type { Explanation } from './agent'

defineProps<{ explanation: Explanation }>()

const stepIcon: Record<string, string> = {
  ok: '✓',
  empty: '∅',
  error: '✕',
  clarification: '?',
  confirmation: '✎',
  refused: '⊘',
}

const gapTitle: Record<string, string> = {
  no_data: 'Нет данных',
  api_error: 'Ошибка',
  ambiguous: 'Неоднозначность',
  incomplete: 'Неполные реквизиты',
  refused: 'Запрещено политикой',
  limit: 'Ограничение выборки',
}

const confirmationTitle: Record<string, string> = {
  PENDING: 'Ждёт вашего решения',
  SIGNED: 'Подтверждено вами и подписано',
  DECLINED: 'Отклонено вами',
  EXPIRED: 'Истекло без ответа',
  CANCELLED: 'Отозвано',
  FAILED: 'Банк отказал в подписи',
  UNKNOWN: 'Статус уточняется',
}
</script>

<template>
  <div class="explain-card">
    <b>Почему так?</b>
    <p class="explain-request">Запрос: {{ explanation.request }}</p>
    <p class="explain-summary">{{ explanation.summary }}</p>

    <section v-if="explanation.steps.length">
      <h4>Что я сделал</h4>
      <ol class="explain-steps">
        <li v-for="step in explanation.steps" :key="step.number" :class="`step-${step.status}`">
          <span class="step-icon" aria-hidden="true">{{ stepIcon[step.status] ?? '•' }}</span>
          <span><b>{{ step.action }}</b> → {{ step.result }}<small v-if="step.source">{{ step.source }}</small></span>
        </li>
      </ol>
    </section>

    <section v-if="explanation.facts.length">
      <h4>Факты из банка</h4>
      <ul class="explain-facts">
        <li v-for="(fact, index) in explanation.facts" :key="index">{{ fact.text }}<small>{{ fact.source }}</small></li>
      </ul>
    </section>

    <section v-if="explanation.calculations.length">
      <h4>Расчёты</h4>
      <ul class="explain-calc">
        <li v-for="(line, index) in explanation.calculations" :key="index">{{ line }}</li>
      </ul>
    </section>

    <section v-if="explanation.assumptions.length">
      <h4>Допущения — это не факты</h4>
      <ul class="explain-assumptions">
        <li v-for="(item, index) in explanation.assumptions" :key="index">
          {{ item.text }}
          <small v-if="item.fragile && item.warning" class="warning">⚠ {{ item.warning }}</small>
        </li>
      </ul>
    </section>

    <section v-if="explanation.gaps.length">
      <h4>Пробелы и ограничения</h4>
      <ul class="explain-gaps">
        <li v-for="(gap, index) in explanation.gaps" :key="index" :class="`gap-${gap.kind}`">
          <b>{{ gapTitle[gap.kind] ?? gap.kind }}.</b> {{ gap.what }}
          <span class="impact">Как это влияет: {{ gap.impact }}</span>
          <span v-if="gap.suggestion" class="suggestion">Что можно сделать: {{ gap.suggestion }}</span>
        </li>
      </ul>
    </section>

    <section v-if="explanation.confirmation" class="explain-confirmation" :class="`confirmation-${explanation.confirmation.status}`">
      <h4>Подтверждение: {{ confirmationTitle[explanation.confirmation.status] ?? explanation.confirmation.status }}</h4>
      <p>{{ explanation.confirmation.text }}</p>
      <small v-if="explanation.confirmation.auditRef">Журнал аудита, событие {{ explanation.confirmation.auditRef }}</small>
    </section>

    <section v-if="explanation.conclusion">
      <h4>Мой ответ</h4>
      <p class="explain-conclusion">{{ explanation.conclusion }}</p>
    </section>

    <p class="explain-basis"><b>Основание:</b> {{ explanation.basis }}</p>
  </div>
</template>
