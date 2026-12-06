<script setup lang="ts">
import { computed, onUnmounted } from 'vue'
import { formatTimestamp, now, timeZone, useNow } from '../time'

const props = defineProps<{ value: string }>()

onUnmounted(useNow())

const shown = computed(() => {
  void timeZone.value // shown again when the time zone changes
  return formatTimestamp(props.value, now.value)
})
</script>

<template>
  <time :datetime="value" :title="shown.title">{{ shown.text }}</time>
</template>
