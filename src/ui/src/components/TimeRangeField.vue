<script setup lang="ts">
import { fromInput, timeRanges, timeZone, toInput } from '../time'

const props = defineProps<{ range: string; from: string; to: string }>()
const emit = defineEmits<{ change: [range: { range: string; from: string; to: string }] }>()

function pick(range: string) {
  // A custom range starts from the last 24 hours, to be adjusted
  if (range === 'custom') {
    const to = new Date()
    emit('change', { range, from: new Date(to.getTime() - 24 * 60 * 60 * 1000).toISOString(), to: to.toISOString() })
  } else {
    emit('change', { range, from: '', to: '' })
  }
}

function edit(field: 'from' | 'to', value: string) {
  emit('change', { range: 'custom', from: props.from, to: props.to, [field]: fromInput(value) })
}
</script>

<template>
  <label>
    Time
    <select :value="range" @change="pick(($event.target as HTMLSelectElement).value)">
      <option v-for="option in timeRanges" :key="option.key" :value="option.key">{{ option.label }}</option>
    </select>
  </label>
  <template v-if="range === 'custom'">
    <label>
      From ({{ timeZone === 'utc' ? 'UTC' : 'local' }})
      <input type="datetime-local" :value="toInput(from)" @change="edit('from', ($event.target as HTMLInputElement).value)" />
    </label>
    <label>
      To ({{ timeZone === 'utc' ? 'UTC' : 'local' }})
      <input type="datetime-local" :value="toInput(to)" @change="edit('to', ($event.target as HTMLInputElement).value)" />
    </label>
  </template>
</template>
