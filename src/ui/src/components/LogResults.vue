<script setup lang="ts">
import { onUnmounted, ref, watch } from 'vue'
import { timeZone } from '../time'

const props = defineProps<{ count: number; more: boolean; loading: boolean; refresh: () => Promise<void> }>()

/** Seconds between automatic refreshes, 0 for off, remembered per browser. */
const intervals = [
  { seconds: 0, label: 'Off' },
  { seconds: 5, label: 'Every 5 seconds' },
  { seconds: 15, label: 'Every 15 seconds' },
  { seconds: 30, label: 'Every 30 seconds' },
  { seconds: 60, label: 'Every minute' },
  { seconds: 300, label: 'Every 5 minutes' },
]
const intervalKey = 'hikyaku.autoRefresh'

function storedInterval(): number {
  try {
    const seconds = Number(localStorage.getItem(intervalKey))
    return intervals.some((option) => option.seconds === seconds) ? seconds : 0
  } catch {
    return 0
  }
}

const interval = ref(storedInterval())
const remaining = ref(interval.value)

watch(interval, (seconds) => {
  remaining.value = seconds
  try {
    localStorage.setItem(intervalKey, String(seconds))
  } catch {
    // Not remembered
  }
})

const ticker = setInterval(async () => {
  if (interval.value === 0 || props.loading || document.hidden) {
    return
  }
  remaining.value -= 1
  if (remaining.value <= 0) {
    remaining.value = interval.value
    await props.refresh()
  }
}, 1000)
onUnmounted(() => clearInterval(ticker))

async function refreshNow() {
  remaining.value = interval.value
  await props.refresh()
}
</script>

<template>
  <div class="results">
    <span>
      {{ count }} shown<template v-if="more">, more below</template>
      <template v-if="interval > 0"> · next refresh in {{ remaining }} s</template>
    </span>
    <span class="results-controls">
      <button type="button" :disabled="loading" @click="refreshNow()">Refresh</button>
      <label>
        Auto-refresh
        <select v-model.number="interval">
          <option v-for="option in intervals" :key="option.seconds" :value="option.seconds">{{ option.label }}</option>
        </select>
      </label>
      <label>
        Times
        <select v-model="timeZone">
          <option value="local">Local</option>
          <option value="utc">UTC</option>
        </select>
      </label>
    </span>
  </div>
</template>
